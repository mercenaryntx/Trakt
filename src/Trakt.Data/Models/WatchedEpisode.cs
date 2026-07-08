using LiteDB;

namespace Trakt.Data.Models;

public class WatchedEpisode
{
    public ObjectId Id { get; set; } = ObjectId.NewObjectId();
    public string ShowTitle { get; set; } = string.Empty;
    public int? ShowTraktId { get; set; }
    public int? ShowTvdbId { get; set; }
    public string? ShowImdbId { get; set; }
    public int Season { get; set; }
    public int Episode { get; set; }
    public string? EpisodeTitle { get; set; }
    public int? TraktEpisodeId { get; set; }
    public int? TvdbEpisodeId { get; set; }
    public DateTime? WatchedAt { get; set; }
    public int PlayCount { get; set; } = 1;
    public int? Rating { get; set; }
    public int? RuntimeMinutes { get; set; }
    public DataSource Source { get; set; }
    public bool SyncedToTrakt { get; set; }
}
