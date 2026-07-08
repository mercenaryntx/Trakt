using LiteDB;

namespace Trakt.Data.Models;

public class ImportRun
{
    public ObjectId Id { get; set; } = ObjectId.NewObjectId();
    public DateTime RunAt { get; set; } = DateTime.UtcNow;
    public DataSource Source { get; set; }
    public int MoviesImported { get; set; }
    public int EpisodesImported { get; set; }
}
