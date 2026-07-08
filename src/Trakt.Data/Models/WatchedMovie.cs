using LiteDB;

namespace Trakt.Data.Models;

public class WatchedMovie
{
    public ObjectId Id { get; set; } = ObjectId.NewObjectId();
    public string Title { get; set; } = string.Empty;
    public int? Year { get; set; }
    public int? TraktId { get; set; }
    public string? ImdbId { get; set; }
    public int? TmdbId { get; set; }
    public int? TvdbId { get; set; }
    public string? TvTimeUuid { get; set; }
    public DateTime? WatchedAt { get; set; }
    public int PlayCount { get; set; } = 1;
    public int? Rating { get; set; }
    public int? RuntimeMinutes { get; set; }
    public DataSource Source { get; set; }
    public bool SyncedToTrakt { get; set; }

    [BsonIgnore]
    public string NormalizedKey => $"{Title.ToLowerInvariant().Trim()}|{Year}";
}
