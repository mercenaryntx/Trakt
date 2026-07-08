using System.Text.Json;
using Trakt.Client.JsonModels;
using Trakt.Data;
using Trakt.Data.Models;

namespace Trakt.Client.Services;

public class TraktImportService(DatabaseContext db)
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task<(int movies, int episodes)> ImportAsync(string dataPath, IProgress<string>? progress = null)
    {
        progress?.Report("Importing watched movies...");
        int totalMovies = await ImportMoviesAsync(dataPath, progress);

        progress?.Report("Importing watch history (episodes)...");
        int totalEpisodes = await ImportHistoryAsync(dataPath, progress);

        progress?.Report("Enriching movie ratings...");
        await EnrichMovieRatingsAsync(dataPath, progress);

        db.ImportRuns.Insert(new ImportRun
        {
            Source = DataSource.Trakt,
            MoviesImported = totalMovies,
            EpisodesImported = totalEpisodes
        });

        return (totalMovies, totalEpisodes);
    }

    private async Task<int> ImportMoviesAsync(string dataPath, IProgress<string>? progress)
    {
        int count = 0;
        var files = GetNumberedFiles(dataPath, "watched-movies-", ".json");

        foreach (var file in files)
        {
            var items = await LoadJsonArrayAsync<TraktWatchedMovie>(file);
            foreach (var item in items)
            {
                if (item.Movie?.Ids == null) continue;

                var traktId = item.Movie.Ids.Trakt;
                if (traktId.HasValue && db.Movies.GetByTraktId(traktId.Value) != null)
                    continue;

                db.Movies.Insert(new WatchedMovie
                {
                    Title = item.Movie.Title,
                    Year = item.Movie.Year,
                    TraktId = item.Movie.Ids.Trakt,
                    ImdbId = item.Movie.Ids.Imdb,
                    TmdbId = item.Movie.Ids.Tmdb,
                    TvdbId = item.Movie.Ids.Tvdb,
                    WatchedAt = item.LastWatchedAt,
                    PlayCount = item.Plays,
                    Source = DataSource.Trakt
                });
                count++;
            }

            progress?.Report($"  Movies: {count} imported");
        }

        return count;
    }

    private async Task<int> ImportHistoryAsync(string dataPath, IProgress<string>? progress)
    {
        int count = 0;
        var files = GetNumberedFiles(dataPath, "watched-history-", ".json");

        // Track episodes already seen in this import to aggregate play counts
        var episodeMap = new Dictionary<string, WatchedEpisode>();

        foreach (var file in files)
        {
            var items = await LoadJsonArrayAsync<TraktHistoryItem>(file);
            foreach (var item in items)
            {
                if (item.Type != "episode" || item.Episode == null || item.Show == null) continue;

                var tvdbShowId = item.Show.Ids.Tvdb;
                if (!tvdbShowId.HasValue) continue;

                var key = $"{tvdbShowId}|{item.Episode.Season}|{item.Episode.Number}";

                if (episodeMap.TryGetValue(key, out var existing))
                {
                    existing.PlayCount++;
                    continue;
                }

                var ep = new WatchedEpisode
                {
                    ShowTitle = item.Show.Title,
                    ShowTraktId = item.Show.Ids.Trakt,
                    ShowTvdbId = tvdbShowId,
                    ShowImdbId = item.Show.Ids.Imdb,
                    Season = item.Episode.Season,
                    Episode = item.Episode.Number,
                    EpisodeTitle = item.Episode.Title,
                    TraktEpisodeId = item.Episode.Ids.Trakt,
                    TvdbEpisodeId = item.Episode.Ids.Tvdb,
                    WatchedAt = item.WatchedAt,
                    PlayCount = 1,
                    Source = DataSource.Trakt
                };

                episodeMap[key] = ep;
                count++;
            }
        }

        // Bulk insert all unique episodes
        db.Episodes.InsertMany(episodeMap.Values);
        progress?.Report($"  Episodes: {count} unique imported");

        return count;
    }

    private async Task EnrichMovieRatingsAsync(string dataPath, IProgress<string>? progress)
    {
        var files = GetNumberedFiles(dataPath, "ratings-movies-", ".json");
        int enriched = 0;

        foreach (var file in files)
        {
            var items = await LoadJsonArrayAsync<TraktMovieRating>(file);
            foreach (var item in items)
            {
                if (item.Movie?.Ids?.Trakt == null) continue;
                var movie = db.Movies.GetByTraktId(item.Movie.Ids.Trakt.Value);
                if (movie == null) continue;

                movie.Rating = item.Rating;
                db.Movies.Update(movie);
                enriched++;
            }
        }

        progress?.Report($"  Enriched {enriched} movie ratings");
    }

    private static IEnumerable<string> GetNumberedFiles(string dir, string prefix, string ext)
    {
        return Directory.EnumerateFiles(dir, $"{prefix}*{ext}")
            .OrderBy(f =>
            {
                var name = Path.GetFileNameWithoutExtension(f);
                var numStr = name[prefix.Length..];
                return int.TryParse(numStr, out var n) ? n : 0;
            });
    }

    private static async Task<List<T>> LoadJsonArrayAsync<T>(string path)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<List<T>>(stream, JsonOpts) ?? [];
    }
}
