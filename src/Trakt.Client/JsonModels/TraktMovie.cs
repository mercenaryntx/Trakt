using System.Text.Json.Serialization;

namespace Trakt.Client.JsonModels;

public class TraktMovie
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("year")]
    public int? Year { get; set; }

    [JsonPropertyName("ids")]
    public TraktIds Ids { get; set; } = new();
}
