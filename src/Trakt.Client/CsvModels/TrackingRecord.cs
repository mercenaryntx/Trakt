using CsvHelper.Configuration.Attributes;

namespace Trakt.Client.CsvModels;

// tracking-prod-records.csv — aggregate counts + individual movie watch events
public class TrackingRecord
{
    [Name("created_at")]
    public string? CreatedAt { get; set; }

    [Name("updated_at")]
    public string? UpdatedAt { get; set; }

    [Name("type-uuid-n")]
    public string? TypeUuidN { get; set; }

    [Name("user_id")]
    public string? UserId { get; set; }

    [Name("type")]
    public string? Type { get; set; }

    [Name("watch_count")]
    public string? WatchCount { get; set; }

    [Name("uuid")]
    public string? Uuid { get; set; }

    [Name("series_id")]
    public string? SeriesId { get; set; }

    [Name("series_name")]
    public string? SeriesName { get; set; }

    [Name("movie_name")]
    public string? MovieName { get; set; }

    [Name("rewatch_count")]
    public string? RewatchCount { get; set; }

    [Name("watch_date")]
    public string? WatchDate { get; set; }

    [Name("entity_type")]
    public string? EntityType { get; set; }

    [Name("unitarian")]
    public string? Unitarian { get; set; }

    [Name("release_date")]
    public string? ReleaseDate { get; set; }
}
