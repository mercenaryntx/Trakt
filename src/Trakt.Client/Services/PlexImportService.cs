using Trakt.Data;
using Trakt.Data.Models;

namespace Trakt.Client.Services;

public class PlexImportService(DatabaseContext db, PlexApiService api)
{
    public async Task<(int movies, int episodes)> ImportAsync(
        string token, string uuid, IProgress<string>? progress, CancellationToken ct = default)
    {
        // Fetch all pages first so we can count total watches per item across the full history
        var allNodes = new List<PlexHistoryNode>();
        string? cursor = null;
        int page = 0;
        do
        {
            page++;
            progress?.Report($"Fetching page {page} ({allNodes.Count} entries so far)...");
            var histPage = await api.FetchPageAsync(token, uuid, cursor, ct);
            if (histPage?.Nodes == null) break;
            allNodes.AddRange(histPage.Nodes.Where(n => n.MetadataItem != null));
            cursor = histPage.PageInfo?.HasNextPage == true ? histPage.PageInfo.EndCursor : null;
        }
        while (cursor != null);

        progress?.Report($"Fetched {allNodes.Count} total history entries. Processing...");

        int movies   = ImportMovies(allNodes);
        int episodes = ImportEpisodes(allNodes);

        await EnrichMoviesAsync(token, progress, ct);

        return (movies, episodes);
    }

    private async Task EnrichMoviesAsync(string token, IProgress<string>? progress, CancellationToken ct)
    {
        var toEnrich = db.Movies.GetBySource(DataSource.Plex)
            .Where(m => m.ImdbId == null && m.TvTimeUuid != null)
            .ToList();

        if (toEnrich.Count == 0) return;

        int done = 0;
        foreach (var movie in toEnrich)
        {
            var (imdbId, tmdbId, tvdbId) = await api.GetMovieGuidsAsync(movie.TvTimeUuid!, token, ct);

            bool changed = false;
            if (imdbId != null && movie.ImdbId  != imdbId)  { movie.ImdbId  = imdbId;  changed = true; }
            if (tmdbId != null && movie.TmdbId  != tmdbId)  { movie.TmdbId  = tmdbId;  changed = true; }
            if (tvdbId != null && movie.TvdbId  != tvdbId)  { movie.TvdbId  = tvdbId;  changed = true; }
            if (changed) db.Movies.Update(movie);

            done++;
            if (done % 25 == 0)
                progress?.Report($"  Enriching IDs: {done}/{toEnrich.Count}...");
        }

        progress?.Report($"  ID enrichment complete: {done}/{toEnrich.Count}");
    }

    private int ImportMovies(List<PlexHistoryNode> nodes)
    {
        var movieNodes = nodes.Where(n => n.MetadataItem?.Type == "MOVIE").ToList();

        // Group by metadata item ID — each group = one movie, group count = play count
        var groups = movieNodes.GroupBy(n => n.MetadataItem!.Id!);

        int imported = 0;
        foreach (var group in groups)
        {
            var plexId   = group.Key;
            var latest   = group.OrderByDescending(n => n.Date).First().MetadataItem!;
            var watchedAt = group.Max(n => n.Date);
            var playCount = group.Count();

            var existing = db.Movies.GetByTvTimeUuid(plexId);
            if (existing != null)
            {
                bool changed = false;
                if (playCount != existing.PlayCount) { existing.PlayCount = playCount; changed = true; }
                if (watchedAt > existing.WatchedAt) { existing.WatchedAt = watchedAt; changed = true; }
                if (changed) db.Movies.Update(existing);
                continue;
            }

            db.Movies.Insert(new WatchedMovie
            {
                Title       = latest.Title ?? string.Empty,
                Year        = latest.Year,
                TvTimeUuid  = plexId,
                WatchedAt   = watchedAt,
                PlayCount   = playCount,
                Source      = DataSource.Plex
            });
            imported++;
        }
        return imported;
    }

    private int ImportEpisodes(List<PlexHistoryNode> nodes)
    {
        var episodeNodes = nodes.Where(n => n.MetadataItem?.Type == "EPISODE").ToList();

        // Group by (show title, season, episode).
        // Episodes sometimes appear twice with different metadata IDs when the same show
        // exists in multiple Plex libraries. Collapse by date: same date = same watch event.
        var groups = episodeNodes.GroupBy(n =>
        (
            ShowTitle: n.MetadataItem!.Grandparent?.Title ?? n.MetadataItem.Title ?? string.Empty,
            Season:    n.MetadataItem.Parent?.Index ?? 0,
            Episode:   n.MetadataItem.Index
        ));

        int imported = 0;
        foreach (var group in groups)
        {
            var key = group.Key;

            // Distinct by date to eliminate library-duplicate entries (same watch, two sources)
            var distinctWatches = group
                .GroupBy(n => n.Date)
                .Select(g => g.First())
                .ToList();

            var latest    = distinctWatches.OrderByDescending(n => n.Date).First().MetadataItem!;
            var watchedAt = distinctWatches.Max(n => n.Date);
            var playCount = distinctWatches.Count;

            var existing = db.Episodes.FindByPlexTitle(key.ShowTitle, key.Season, key.Episode);
            if (existing != null)
            {
                bool changed = false;
                if (playCount != existing.PlayCount) { existing.PlayCount = playCount; changed = true; }
                if (watchedAt > existing.WatchedAt) { existing.WatchedAt = watchedAt; changed = true; }
                if (changed) db.Episodes.Update(existing);
                continue;
            }

            db.Episodes.Insert(new WatchedEpisode
            {
                ShowTitle    = key.ShowTitle,
                Season       = key.Season,
                Episode      = key.Episode,
                EpisodeTitle = latest.Title,
                WatchedAt    = watchedAt,
                PlayCount    = playCount,
                Source       = DataSource.Plex
            });
            imported++;
        }
        return imported;
    }
}
