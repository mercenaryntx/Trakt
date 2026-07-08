using System.Text.Json.Serialization;

namespace Trakt.Client.JsonModels;

// Item in watched-movies-*.json
public class TraktWatchedMovie
{
    [JsonPropertyName("plays")]
    public int Plays { get; set; }

    [JsonPropertyName("last_watched_at")]
    public DateTime? LastWatchedAt { get; set; }

    [JsonPropertyName("last_updated_at")]
    public DateTime? LastUpdatedAt { get; set; }

    [JsonPropertyName("total_count")]
    public int? TotalCount { get; set; }

    [JsonPropertyName("movie")]
    public TraktMovie Movie { get; set; } = new();
}
