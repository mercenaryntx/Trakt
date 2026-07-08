using LiteDB;
using Trakt.Data.Models;

namespace Trakt.Data.Repositories;

public class WatchedEpisodeRepository : IRepository<WatchedEpisode>
{
    private readonly ILiteCollection<WatchedEpisode> _col;

    public WatchedEpisodeRepository(ILiteDatabase db)
    {
        _col = db.GetCollection<WatchedEpisode>("watched_episodes");
        _col.EnsureIndex(x => x.ShowTvdbId);
        _col.EnsureIndex(x => x.Source);
        _col.EnsureIndex("show_season_ep", "$.ShowTvdbId + '_' + $.Season + '_' + $.Episode");
    }

    public WatchedEpisode? GetById(string id) => _col.FindById(new ObjectId(id));
    public IEnumerable<WatchedEpisode> GetAll() => _col.FindAll();
    public IEnumerable<WatchedEpisode> GetBySource(DataSource source) => _col.Find(x => x.Source == source);
    public IEnumerable<WatchedEpisode> GetByShow(int tvdbShowId) => _col.Find(x => x.ShowTvdbId == tvdbShowId);

    public WatchedEpisode? FindExact(int tvdbShowId, int season, int episode, DataSource source) =>
        _col.FindOne(x => x.ShowTvdbId == tvdbShowId && x.Season == season && x.Episode == episode && x.Source == source);

    public WatchedEpisode? FindByPlexTitle(string showTitle, int season, int episode) =>
        _col.FindOne(x => x.Source == DataSource.Plex && x.ShowTitle == showTitle && x.Season == season && x.Episode == episode);

    public void Insert(WatchedEpisode entity) => _col.Insert(entity);

    public void InsertMany(IEnumerable<WatchedEpisode> entities) => _col.InsertBulk(entities);

    public bool Update(WatchedEpisode entity) => _col.Update(entity);

    public int Upsert(WatchedEpisode entity)
    {
        _col.Upsert(entity);
        return 1;
    }

    public int UpsertMany(IEnumerable<WatchedEpisode> entities)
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

    public void MarkSynced(ObjectId id)
    {
        var ep = _col.FindById(id);
        if (ep != null)
        {
            ep.SyncedToTrakt = true;
            _col.Update(ep);
        }
    }

    public IEnumerable<WatchedEpisode> GetRated() => _col.Find(x => x.Rating != null);
}
