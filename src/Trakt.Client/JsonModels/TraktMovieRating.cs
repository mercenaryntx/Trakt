using System.Text.Json.Serialization;

namespace Trakt.Client.JsonModels;

// Item in ratings-movies-*.json
public class TraktMovieRating
{
    [JsonPropertyName("rated_at")]
    public DateTime RatedAt { get; set; }

    [JsonPropertyName("rating")]
    public int Rating { get; set; }

    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    [JsonPropertyName("movie")]
    public TraktMovie Movie { get; set; } = new();
}
