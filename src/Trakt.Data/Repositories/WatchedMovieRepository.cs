using LiteDB;
using Trakt.Data.Models;

namespace Trakt.Data.Repositories;

public class WatchedMovieRepository : IRepository<WatchedMovie>
{
    private readonly ILiteCollection<WatchedMovie> _col;

    public WatchedMovieRepository(ILiteDatabase db)
    {
        _col = db.GetCollection<WatchedMovie>("watched_movies");
        _col.EnsureIndex(x => x.TvTimeUuid);
        _col.EnsureIndex(x => x.TraktId);
        _col.EnsureIndex(x => x.TvdbId);
        _col.EnsureIndex(x => x.Source);
    }

    public WatchedMovie? GetById(string id) => _col.FindById(new ObjectId(id));
    public IEnumerable<WatchedMovie> GetAll() => _col.FindAll();
    public IEnumerable<WatchedMovie> GetBySource(DataSource source) => _col.Find(x => x.Source == source);

    public WatchedMovie? GetByTraktId(int traktId) => _col.FindOne(x => x.TraktId == traktId);
    public WatchedMovie? GetByTvTimeUuid(string uuid) => _col.FindOne(x => x.TvTimeUuid == uuid);

    public void Insert(WatchedMovie entity) => _col.Insert(entity);

    public void InsertMany(IEnumerable<WatchedMovie> entities)
    {
        _col.InsertBulk(entities);
    }

    public bool Update(WatchedMovie entity) => _col.Update(entity);

    public int Upsert(WatchedMovie entity)
    {
        _col.Upsert(entity);
        return 1;
    }

    public int UpsertMany(IEnumerable<WatchedMovie> entities)
    {
        int count = 0;
        foreach (var e in entities)
        {
            _col.Upsert(e);
            count++;
        }
        return count;
    }

    public int Count() => _col.Count();
    public int CountBySource(DataSource source) => _col.Count(x => x.Source == source);

    public void EnrichRating(string titleLower, int rating)
    {
        var movie = _col.FindOne(x => x.Source == DataSource.TVTime && x.Title.ToLower() == titleLower);
        if (movie != null)
        {
            movie.Rating = rating;
            _col.Update(movie);
        }
    }

    public void MarkSynced(ObjectId id)
    {
        var movie = _col.FindById(id);
        if (movie != null)
        {
            movie.SyncedToTrakt = true;
            _col.Update(movie);
        }
    }
}
