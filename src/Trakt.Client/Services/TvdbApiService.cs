using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Trakt.Client.Services;

public class TvdbApiService(HttpClient http, TvdbApiConfig config)
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<bool> LoginAsync()
    {
        if (string.IsNullOrWhiteSpace(config.ApiKey)) return false;

        var resp = await http.PostAsJsonAsync("login", new { apikey = config.ApiKey });
        if (!resp.IsSuccessStatusCode) return false;

        var result = await resp.Content.ReadFromJsonAsync<TvdbDataWrapper<TvdbTokenData>>(JsonOpts);
        var token = result?.Data?.Token;
        if (token == null) return false;

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return true;
    }

    // Returns null on 404/error, empty RemoteIds list when found but no IDs mapped
    public async Task<TvdbMovieExtended?> GetMovieExtendedAsync(int tvdbId)
    {
        var resp = await http.GetAsync($"movies/{tvdbId}/extended?short=true");
        if (!resp.IsSuccessStatusCode) return null;
        var result = await resp.Content.ReadFromJsonAsync<TvdbDataWrapper<TvdbMovieExtended>>(JsonOpts);
        return result?.Data;
    }
}

public record TvdbApiConfig(string ApiKey, string ApiBaseUrl);

// ─── DTOs ─────────────────────────────────────────────────────────────────────

class TvdbDataWrapper<T>
{
    public T? Data { get; set; }
    public string? Status { get; set; }
}

class TvdbTokenData
{
    public string? Token { get; set; }
}

public class TvdbMovieExtended
{
    public int Id { get; set; }
    public string? Name { get; set; }

    [JsonPropertyName("remoteIds")]
    public List<TvdbRemoteId>? RemoteIds { get; set; }
}

public class TvdbRemoteId
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("type")]
    public int Type { get; set; }

    [JsonPropertyName("sourceName")]
    public string? SourceName { get; set; }
}
