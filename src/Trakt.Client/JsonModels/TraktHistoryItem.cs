using System.Text.Json.Serialization;

namespace Trakt.Client.JsonModels;

// Item in watched-history-*.json
public class TraktHistoryItem
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("watched_at")]
    public DateTime WatchedAt { get; set; }

    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("movie")]
    public TraktMovie? Movie { get; set; }

    [JsonPropertyName("show")]
    public TraktShow? Show { get; set; }

    [JsonPropertyName("episode")]
    public TraktEpisode? Episode { get; set; }
}
