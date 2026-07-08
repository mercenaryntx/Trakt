using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trakt.Client.Services;

public class PlexApiService(HttpClient http)
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    // Metadata response has both "guid" (string) and "Guid" (array) on the same object.
    // Case-insensitive matching collides them, so use exact-case options here.
    private static readonly JsonSerializerOptions MetadataJsonOpts = new();

    private const string WatchHistoryQuery = """
        query GetWatchHistoryHub($uuid: ID = "", $first: PaginationInt!, $after: String) {
          user(id: $uuid) {
            watchHistory(first: $first, after: $after) {
              nodes {
                metadataItem {
                  id title type index year
                  parent { index title key type }
                  grandparent { index title key type }
                }
                date
                id
              }
              pageInfo { hasNextPage endCursor }
            }
          }
        }
        """;

    public async Task<PlexHistoryPage?> FetchPageAsync(
        string token, string uuid, string? cursor, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://community.plex.tv/api");

        // Plex requires these client-identification headers in addition to the token
        req.Headers.TryAddWithoutValidation("accept", "*/*");
        req.Headers.TryAddWithoutValidation("accept-language", "en-US,en;q=0.9");
        req.Headers.TryAddWithoutValidation("origin", "https://app.plex.tv");
        req.Headers.TryAddWithoutValidation("referer", "https://app.plex.tv/");
        req.Headers.TryAddWithoutValidation("user-agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/149.0.0.0 Safari/537.36");
        req.Headers.TryAddWithoutValidation("x-plex-client-identifier", "jiw406w1takqropvkap3hao3");
        req.Headers.TryAddWithoutValidation("x-plex-platform", "Chrome");
        req.Headers.TryAddWithoutValidation("x-plex-product", "Plex Web");
        req.Headers.TryAddWithoutValidation("x-plex-version", "4.160.0");
        req.Headers.TryAddWithoutValidation("x-plex-token", token);

        // Omit "after" entirely when null — sending "after": null causes a 400
        object variables = cursor == null
            ? new { first = 50, uuid }
            : (object)new { first = 50, after = cursor, uuid };

        req.Content = JsonContent.Create(new
        {
            query = WatchHistoryQuery,
            variables,
            operationName = "GetWatchHistoryHub"
        });

        var resp = await http.SendAsync(req, ct);
        var rawBody = await resp.Content.ReadAsStringAsync(ct);

        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Plex API returned {(int)resp.StatusCode} {resp.StatusCode}. Body: {rawBody}",
                null, resp.StatusCode);

        var result = JsonSerializer.Deserialize<PlexApiResponse>(rawBody, JsonOpts);
        return result?.Data?.User?.WatchHistory;
    }

    public async Task<(string? ImdbId, int? TmdbId, int? TvdbId)> GetMovieGuidsAsync(
        string plexId, string token, CancellationToken ct = default)
    {
        // metadataItem.id from GraphQL may be a full plex URI ("plex://movie/<hex>").
        // The discover API path needs only the trailing hex segment.
        var lastSlash = plexId.LastIndexOf('/');
        var metadataId = lastSlash >= 0 ? plexId[(lastSlash + 1)..] : plexId;

        var url = $"https://discover.provider.plex.tv/library/metadata/{metadataId}" +
                  $"?X-Plex-Token={Uri.EscapeDataString(token)}" +
                  "&X-Plex-Product=Plex+Web&X-Plex-Version=4.160.0" +
                  "&X-Plex-Client-Identifier=jiw406w1takqropvkap3hao3&X-Plex-Platform=Chrome";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("accept", "application/json");

        var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return default;

        var body = await resp.Content.ReadAsStringAsync(ct);
        var root = JsonSerializer.Deserialize<PlexMetadataResponse>(body, MetadataJsonOpts);
        var guids = root?.MediaContainer?.Metadata?.FirstOrDefault()?.Guid;
        if (guids == null) return default;

        string? imdbId = null;
        int? tmdbId = null, tvdbId = null;

        foreach (var g in guids)
        {
            if (g.Id == null) continue;
            if (g.Id.StartsWith("imdb://"))  imdbId = g.Id[7..];
            else if (g.Id.StartsWith("tmdb://") && int.TryParse(g.Id[7..], out var t)) tmdbId = t;
            else if (g.Id.StartsWith("tvdb://") && int.TryParse(g.Id[7..], out var v)) tvdbId = v;
        }

        return (imdbId, tmdbId, tvdbId);
    }
}

// ─── DTOs ─────────────────────────────────────────────────────────────────────

class PlexApiResponse
{
    public PlexApiData? Data { get; set; }
}

class PlexApiData
{
    public PlexUser? User { get; set; }
}

class PlexUser
{
    public PlexHistoryPage? WatchHistory { get; set; }
}

public class PlexHistoryPage
{
    public List<PlexHistoryNode>? Nodes { get; set; }
    public PlexPageInfo? PageInfo { get; set; }
}

public class PlexHistoryNode
{
    public PlexMetadataItem? MetadataItem { get; set; }
    public DateTime? Date { get; set; }
    public string? Id { get; set; }
}

public class PlexMetadataItem
{
    public string? Id { get; set; }
    public string? Title { get; set; }
    public string? Type { get; set; }
    public int Index { get; set; }
    public int? Year { get; set; }
    public PlexParentItem? Parent { get; set; }
    public PlexParentItem? Grandparent { get; set; }
}

public class PlexParentItem
{
    public int Index { get; set; }
    public string? Title { get; set; }
    public string? Key { get; set; }
    public string? Type { get; set; }
}

public class PlexPageInfo
{
    public bool HasNextPage { get; set; }
    public string? EndCursor { get; set; }
}

class PlexMetadataResponse
{
    public PlexMediaContainer? MediaContainer { get; set; }
}

class PlexMediaContainer
{
    public List<PlexMetadataEntry>? Metadata { get; set; }
}

class PlexMetadataEntry
{
    [JsonPropertyName("Guid")]
    public List<PlexGuid>? Guid { get; set; }
}

class PlexGuid
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }
}
