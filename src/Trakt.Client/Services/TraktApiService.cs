using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trakt.Data;
using Trakt.Data.Models;

namespace Trakt.Client.Services;

public class TraktApiService(HttpClient http, DatabaseContext db, TraktApiConfig config)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // ─── OAuth Device Flow ────────────────────────────────────────────────────

    public async Task<DeviceCodeResponse> RequestDeviceCodeAsync()
    {
        var response = await http.PostAsJsonAsync("/oauth/device/code",
            new { client_id = config.ClientId });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<DeviceCodeResponse>(JsonOpts)
               ?? throw new InvalidOperationException("Empty device code response");
    }

    public async Task<bool> PollForTokenAsync(string deviceCode, int intervalSeconds, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), ct);

            var response = await http.PostAsJsonAsync("/oauth/device/token", new
            {
                code = deviceCode,
                client_id = config.ClientId,
                client_secret = config.ClientSecret
            });

            if (response.StatusCode == System.Net.HttpStatusCode.BadRequest) continue; // still waiting
            if (!response.IsSuccessStatusCode) return false;

            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(JsonOpts)
                        ?? throw new InvalidOperationException("Empty token response");

            db.SaveToken(token.AccessToken, token.RefreshToken, token.ExpiresIn);
            SetAuthHeader(token.AccessToken);
            return true;
        }
        return false;
    }

    public bool TryLoadStoredToken()
    {
        var token = db.GetCurrentToken();
        if (token == null) return false;
        SetAuthHeader(token.AccessToken);
        return true;
    }

    private void SetAuthHeader(string token) =>
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    // ─── Sync History ─────────────────────────────────────────────────────────

    public async Task<SyncHistoryResult> AddToHistoryAsync(SyncHistoryRequest request)
    {
        var response = await http.PostAsJsonAsync("/sync/history", request, JsonOpts);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<SyncHistoryResult>(JsonOpts)
               ?? new SyncHistoryResult();
    }

    public async Task<SyncHistoryResult> SyncMoviesAsync(IEnumerable<WatchedMovie> movies, bool dryRun)
    {
        var total = new SyncHistoryResult();
        var batches = movies
            .Select(m => new SyncMovieItem
            {
                WatchedAt = m.WatchedAt?.ToString("O") ?? "unknown",
                Title = m.Title,
                Year = m.Year,
                Ids = m.TraktId.HasValue || m.ImdbId != null || m.TmdbId.HasValue
                    ? new SyncIds { Trakt = m.TraktId, Imdb = m.ImdbId, Tmdb = m.TmdbId }
                    : null
            })
            .Chunk(100);

        foreach (var batch in batches)
        {
            if (!dryRun)
            {
                var result = await AddToHistoryAsync(new SyncHistoryRequest { Movies = [.. batch] });
                total.Added.Movies += result.Added.Movies;
                total.NotFound.Movies.AddRange(result.NotFound.Movies);
                await Task.Delay(300); // respect rate limit
            }
            else
            {
                total.Added.Movies += batch.Length;
            }
        }

        return total;
    }

    public async Task<SyncHistoryResult> SyncEpisodesAsync(IEnumerable<WatchedEpisode> episodes, bool dryRun)
    {
        var total = new SyncHistoryResult();

        // Group by show
        var byShow = episodes
            .Where(e => e.ShowTvdbId.HasValue)
            .GroupBy(e => new { e.ShowTvdbId, e.ShowTitle, e.ShowTraktId, e.ShowImdbId });

        foreach (var showGroup in byShow)
        {
            var seasonGroups = showGroup
                .GroupBy(e => e.Season)
                .Select(sg => new SyncSeason
                {
                    Number = sg.Key,
                    Episodes = sg.Select(e => new SyncEpisodeItem
                    {
                        WatchedAt = e.WatchedAt?.ToString("O") ?? "unknown",
                        Number = e.Episode
                    }).ToList()
                }).ToList();

            var showItem = new SyncShowItem
            {
                Title = showGroup.Key.ShowTitle,
                Ids = new SyncIds { Tvdb = showGroup.Key.ShowTvdbId, Trakt = showGroup.Key.ShowTraktId },
                Seasons = seasonGroups
            };

            if (!dryRun)
            {
                var result = await AddToHistoryAsync(new SyncHistoryRequest { Shows = [showItem] });
                total.Added.Episodes += result.Added.Episodes;
                await Task.Delay(300);
            }
            else
            {
                total.Added.Episodes += showGroup.Count();
            }
        }

        return total;
    }

    // ─── Media Details ─────────────────────────────────────────────────────────

    public async Task<MovieDetails?> GetMovieDetailsAsync(string traktIdOrSlug)
    {
        var response = await http.GetAsync($"/movies/{traktIdOrSlug}?extended=full");
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<MovieDetails>(JsonOpts);
    }
}

// ─── DTOs ──────────────────────────────────────────────────────────────────────

public record TraktApiConfig(string ClientId, string ClientSecret, string ApiBaseUrl);

public class DeviceCodeResponse
{
    [JsonPropertyName("device_code")] public string DeviceCode { get; set; } = string.Empty;
    [JsonPropertyName("user_code")] public string UserCode { get; set; } = string.Empty;
    [JsonPropertyName("verification_url")] public string VerificationUrl { get; set; } = string.Empty;
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    [JsonPropertyName("interval")] public int Interval { get; set; }
}

public class TokenResponse
{
    [JsonPropertyName("access_token")] public string AccessToken { get; set; } = string.Empty;
    [JsonPropertyName("refresh_token")] public string? RefreshToken { get; set; }
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
}

public class SyncHistoryRequest
{
    [JsonPropertyName("movies")] public List<SyncMovieItem>? Movies { get; set; }
    [JsonPropertyName("shows")] public List<SyncShowItem>? Shows { get; set; }
}

public class SyncMovieItem
{
    [JsonPropertyName("watched_at")] public string? WatchedAt { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("year")] public int? Year { get; set; }
    [JsonPropertyName("ids")] public SyncIds? Ids { get; set; }
}

public class SyncShowItem
{
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("ids")] public SyncIds? Ids { get; set; }
    [JsonPropertyName("seasons")] public List<SyncSeason> Seasons { get; set; } = [];
}

public class SyncSeason
{
    [JsonPropertyName("number")] public int Number { get; set; }
    [JsonPropertyName("episodes")] public List<SyncEpisodeItem> Episodes { get; set; } = [];
}

public class SyncEpisodeItem
{
    [JsonPropertyName("watched_at")] public string? WatchedAt { get; set; }
    [JsonPropertyName("number")] public int Number { get; set; }
}

public class SyncIds
{
    [JsonPropertyName("trakt")] public int? Trakt { get; set; }
    [JsonPropertyName("imdb")] public string? Imdb { get; set; }
    [JsonPropertyName("tmdb")] public int? Tmdb { get; set; }
    [JsonPropertyName("tvdb")] public int? Tvdb { get; set; }
}

public class SyncHistoryResult
{
    [JsonPropertyName("added")] public SyncAdded Added { get; set; } = new();
    [JsonPropertyName("not_found")] public SyncNotFound NotFound { get; set; } = new();
}

public class SyncAdded
{
    [JsonPropertyName("movies")] public int Movies { get; set; }
    [JsonPropertyName("episodes")] public int Episodes { get; set; }
}

public class SyncNotFound
{
    [JsonPropertyName("movies")] public List<object> Movies { get; set; } = [];
    [JsonPropertyName("episodes")] public List<object> Episodes { get; set; } = [];
}

public class MovieDetails
{
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("year")] public int? Year { get; set; }
    [JsonPropertyName("runtime")] public int? Runtime { get; set; }
    [JsonPropertyName("imdb")] public string? Imdb { get; set; }
}
