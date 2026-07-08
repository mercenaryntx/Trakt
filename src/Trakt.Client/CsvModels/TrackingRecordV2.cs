using CsvHelper.Configuration.Attributes;

namespace Trakt.Client.CsvModels;

// tracking-prod-records-v2.csv — one row per individual episode watch event
public class TrackingRecordV2
{
    [Name("gsi")]
    public string? Gsi { get; set; }

    [Name("series_name")]
    public string? SeriesName { get; set; }

    [Name("season_number")]
    public string? SeasonNumber { get; set; }

    [Name("key")]
    public string? Key { get; set; }

    [Name("user_id")]
    public string? UserId { get; set; }

    [Name("created_at")]
    public string? CreatedAt { get; set; }

    [Name("s_id")]
    public string? ShowId { get; set; }

    [Name("ep_id")]
    public string? EpId { get; set; }

    [Name("episode_id")]
    public string? EpisodeId { get; set; }

    [Name("episode_number")]
    public string? EpisodeNumber { get; set; }

    [Name("s_no")]
    public string? SeasonNo { get; set; }

    [Name("runtime")]
    public string? Runtime { get; set; }

    [Name("ep_no")]
    public string? EpisodeNo { get; set; }

    [Name("rewatch_count")]
    public string? RewatchCount { get; set; }

    [Name("is_unitary")]
    public string? IsUnitary { get; set; }

    [Name("is_special")]
    public string? IsSpecial { get; set; }
}
