using System.Text.Json.Serialization;

namespace Trakt.Client.JsonModels;

public class TraktEpisode
{
    [JsonPropertyName("season")]
    public int Season { get; set; }

    [JsonPropertyName("number")]
    public int Number { get; set; }

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("ids")]
    public TraktIds Ids { get; set; } = new();
}
