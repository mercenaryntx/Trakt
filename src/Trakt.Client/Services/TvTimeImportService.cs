using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CsvHelper;
using CsvHelper.Configuration;
using Spectre.Console;
using Trakt.Client.CsvModels;
using Trakt.Data;
using Trakt.Data.Models;

namespace Trakt.Client.Services;

public partial class TvTimeImportService(DatabaseContext db, TvdbApiService tvdb)
{
    private static readonly CsvConfiguration CsvConfig = new(CultureInfo.InvariantCulture)
    {
        HasHeaderRecord = true,
        MissingFieldFound = null,
        BadDataFound = null
    };

    [GeneratedRegex(@"watch-episode-(\d+)")]
    private static partial Regex GsiTimestampRegex();

    public async Task<(int movies, int episodes, List<string> noImdbId)> ImportAsync(string dataPath, IProgress<string>? progress = null)
    {
        int totalMovies = 0;
        int totalEpisodes = 0;

        progress?.Report("Loading movies JSON files...");
        var jsonLookup = LoadMovieJsonLookup(dataPath);

        progress?.Report("Importing episodes from tracking-prod-records-v2.csv...");
        totalEpisodes = await ImportEpisodesAsync(dataPath, progress);

        progress?.Report("Importing movies from tracking-prod-records.csv...");
        totalMovies = await ImportMoviesAsync(dataPath, progress, jsonLookup);

        progress?.Report("Enriching movie ratings from ratings-live-votes.csv...");
        await EnrichMovieRatingsAsync(dataPath, progress);

        progress?.Report("Enriching episode ratings from ratings files...");
        await EnrichEpisodeRatingsAsync(dataPath, progress);

        progress?.Report("Logging in to TVDB...");
        if (await tvdb.LoginAsync())
        {
            progress?.Report("Enriching movies with TVDB remote IDs...");
            await TvdbEnrichMoviesAsync(progress);
        }

        // Movies with a TVDB ID that still have no IMDB ID after all enrichment attempts
        var noImdbId = db.Movies.GetBySource(DataSource.TVTime)
            .Where(m => m.TvdbId.HasValue && m.ImdbId == null)
            .OrderBy(m => m.Title)
            .Select(m => $"{m.Title} (TVDB {m.TvdbId})")
            .ToList();

        db.ImportRuns.Insert(new ImportRun
        {
            Source = DataSource.TVTime,
            MoviesImported = totalMovies,
            EpisodesImported = totalEpisodes
        });

        return (totalMovies, totalEpisodes, noImdbId);
    }

    private async Task TvdbEnrichMoviesAsync(IProgress<string>? progress)
    {
        // Only call TVDB for movies that have a TVDB ID but no IMDB ID yet
        // (movies that already have imdb_id from the JSON are skipped automatically)
        var toEnrich = db.Movies.GetBySource(DataSource.TVTime)
            .Where(m => m.TvdbId.HasValue && m.ImdbId == null)
            .ToList();

        int done = 0;
        foreach (var movie in toEnrich)
        {
            var extended = await tvdb.GetMovieExtendedAsync(movie.TvdbId!.Value);
            if (extended?.RemoteIds?.Count > 0 && ApplyRemoteIds(movie, extended.RemoteIds) > 0)
                db.Movies.Update(movie);

            done++;
            if (done % 50 == 0)
                progress?.Report($"  TVDB enrichment: {done}/{toEnrich.Count}");
        }

        progress?.Report($"  TVDB enrichment complete: {done}/{toEnrich.Count}");
    }

    private static int ApplyRemoteIds(Data.Models.WatchedMovie movie, List<TvdbRemoteId> remoteIds)
    {
        int mapped = 0;
        foreach (var rid in remoteIds)
        {
            switch (rid.SourceName)
            {
                case "IMDB":
                    if (movie.ImdbId == null && !string.IsNullOrWhiteSpace(rid.Id))
                    {
                        movie.ImdbId = rid.Id;
                        mapped++;
                    }
                    break;
                case "TheMovieDB.com":
                    if (movie.TmdbId == null && int.TryParse(rid.Id, out var tmdb))
                    {
                        movie.TmdbId = tmdb;
                        mapped++;
                    }
                    break;
                case "Trakt.tv":
                    if (movie.TraktId == null && int.TryParse(rid.Id, out var trakt))
                    {
                        movie.TraktId = trakt;
                        mapped++;
                    }
                    break;
            }
        }
        return mapped;
    }

    private async Task<int> ImportEpisodesAsync(string dataPath, IProgress<string>? progress)
    {
        var filePath = Path.Combine(dataPath, "tracking-prod-records-v2.csv");
        if (!File.Exists(filePath)) return 0;

        int count = 0;
        int batch = 0;
        const int chunkSize = 500;

        using var reader = new StreamReader(filePath);
        using var csv = new CsvReader(reader, CsvConfig);

        // In-memory seen set catches within-batch duplicates that the DB check would miss
        var seen = new HashSet<string>();
        var buffer = new List<WatchedEpisode>(chunkSize);

        await foreach (var record in csv.GetRecordsAsync<TrackingRecordV2>())
        {
            // Only actual watch events; skip user-series (followed shows), for-later, etc.
            if (record.Key is not { } k ||
                (!k.StartsWith("watch-episode-", StringComparison.Ordinal) &&
                 !k.StartsWith("rewatch-episode-", StringComparison.Ordinal)))
                continue;

            var episode = MapEpisode(record);
            if (episode == null) continue;

            if (episode.ShowTvdbId.HasValue)
            {
                var deupKey = $"{episode.ShowTvdbId}|{episode.Season}|{episode.Episode}";
                if (!seen.Add(deupKey))
                {
                    // Already queued in this batch — just bump the play count on the buffered entry
                    var buffered = buffer.LastOrDefault(e =>
                        e.ShowTvdbId == episode.ShowTvdbId && e.Season == episode.Season && e.Episode == episode.Episode);
                    if (buffered != null) buffered.PlayCount++;
                    continue;
                }

                var existing = db.Episodes.FindExact(episode.ShowTvdbId.Value, episode.Season, episode.Episode, DataSource.TVTime);
                if (existing != null)
                {
                    if (existing.WatchedAt != episode.WatchedAt)
                    {
                        existing.PlayCount++;
                        db.Episodes.Update(existing);
                    }
                    continue;
                }
            }

            buffer.Add(episode);

            if (buffer.Count >= chunkSize)
            {
                db.Episodes.InsertMany(buffer);
                count += buffer.Count;
                batch++;
                progress?.Report($"  Episodes: {count} imported (batch {batch})");
                buffer.Clear();
            }
        }

        if (buffer.Count > 0)
        {
            db.Episodes.InsertMany(buffer);
            count += buffer.Count;
        }

        return count;
    }

    private async Task<int> ImportMoviesAsync(
        string dataPath, IProgress<string>? progress, Dictionary<string, TvTimeMovieEntry> jsonLookup)
    {
        var filePath = Path.Combine(dataPath, "tracking-prod-records.csv");
        if (!File.Exists(filePath)) return 0;

        int count = 0;
        using var reader = new StreamReader(filePath);
        using var csv = new CsvReader(reader, CsvConfig);

        await foreach (var record in csv.GetRecordsAsync<TrackingRecord>())
        {
            // Only actual watch events; skip watchlist (follow) and want-to-watch (towatch) entries
            if (record.Type is not ("watch" or "rewatch" or "rewatch_count")) continue;
            if (string.IsNullOrWhiteSpace(record.MovieName)) continue;

            // Skip duplicates by uuid
            if (!string.IsNullOrWhiteSpace(record.Uuid) &&
                db.Movies.GetByTvTimeUuid(record.Uuid) != null) continue;

            var movie = MapMovie(record);
            if (movie == null) continue;

            // Enrich with IDs from JSON lookup
            if (!string.IsNullOrWhiteSpace(record.Uuid) &&
                jsonLookup.TryGetValue(record.Uuid, out var jsonEntry))
            {
                movie.TvdbId         = jsonEntry.TvdbId;
                movie.ImdbId         = jsonEntry.ImdbId;   // directly from meta.imdb_id when present
                movie.Year         ??= jsonEntry.Year;
                movie.RuntimeMinutes ??= jsonEntry.RuntimeMinutes;
                movie.WatchedAt    ??= jsonEntry.WatchedAt;
            }

            db.Movies.Insert(movie);
            count++;
        }

        // If no individual movie records found AND this is a fresh DB, fall back to ratings file.
        // Guard against re-run: if TVTime movies already exist, dedup causes count=0 but we must NOT re-insert ratings.
        if (count == 0 && db.Movies.CountBySource(DataSource.TVTime) == 0)
            count = await ImportMoviesFromRatingsAsync(dataPath, progress, jsonLookup);

        return count;
    }

    // Fallback: extract unique movie titles from ratings file when individual watch records aren't present
    private async Task<int> ImportMoviesFromRatingsAsync(
        string dataPath, IProgress<string>? progress, Dictionary<string, TvTimeMovieEntry> jsonLookup)
    {
        var filePath = Path.Combine(dataPath, "ratings-live-votes.csv");
        if (!File.Exists(filePath)) return 0;

        int count = 0;
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var reader = new StreamReader(filePath);
        using var csv = new CsvReader(reader, CsvConfig);

        await foreach (var vote in csv.GetRecordsAsync<LiveVote>())
        {
            if (vote.EpisodeId != "0") continue;
            if (string.IsNullOrWhiteSpace(vote.MovieName)) continue;
            if (!seenTitles.Add(vote.MovieName)) continue;

            var rating = ParseVoteKeyRating(vote.VoteKey);
            var movie = new WatchedMovie
            {
                Title = vote.MovieName,
                TvTimeUuid = vote.Uuid,
                Rating = rating,
                Source = DataSource.TVTime,
                PlayCount = 1
            };

            if (!string.IsNullOrWhiteSpace(vote.Uuid) &&
                jsonLookup.TryGetValue(vote.Uuid, out var jsonEntry))
            {
                movie.TvdbId         = jsonEntry.TvdbId;
                movie.ImdbId         = jsonEntry.ImdbId;
                movie.Year         ??= jsonEntry.Year;
                movie.RuntimeMinutes ??= jsonEntry.RuntimeMinutes;
                movie.WatchedAt    ??= jsonEntry.WatchedAt;
            }

            db.Movies.Insert(movie);
            count++;
        }

        progress?.Report($"  Built {count} movie entries from ratings file (no individual watch records found)");
        return count;
    }

    private async Task EnrichMovieRatingsAsync(string dataPath, IProgress<string>? progress)
    {
        var filePath = Path.Combine(dataPath, "ratings-live-votes.csv");
        if (!File.Exists(filePath)) return;

        int enriched = 0;
        using var reader = new StreamReader(filePath);
        using var csv = new CsvReader(reader, CsvConfig);

        await foreach (var vote in csv.GetRecordsAsync<LiveVote>())
        {
            if (vote.EpisodeId != "0") continue;
            if (string.IsNullOrWhiteSpace(vote.MovieName)) continue;

            var rating = ParseVoteKeyRating(vote.VoteKey);
            if (rating == null) continue;

            db.Movies.EnrichRating(vote.MovieName.ToLowerInvariant(), rating.Value);
            enriched++;
        }

        progress?.Report($"  Enriched {enriched} movie ratings");
    }

    private async Task EnrichEpisodeRatingsAsync(string dataPath, IProgress<string>? progress)
    {
        int enriched = 0;
        var ratingFiles = new[]
        {
            "ratings-prod-episode_votes.csv",
            "ratings-v2-prod-votes.csv",
            "ratings-3-prod-episode_votes.csv"
        };

        foreach (var fileName in ratingFiles)
        {
            var filePath = Path.Combine(dataPath, fileName);
            if (!File.Exists(filePath)) continue;

            // These files have episode_id, season_number, episode_number columns — map as best we can
            using var reader = new StreamReader(filePath);
            var headerLine = await reader.ReadLineAsync() ?? string.Empty;
            var headers = headerLine.Split(',');

            int epIdIdx = Array.IndexOf(headers, "episode_id");
            int seasonIdx = Array.IndexOf(headers, "season_number");
            int epNumIdx = Array.IndexOf(headers, "episode_number");
            int voteKeyIdx = Array.IndexOf(headers, "vote_key");
            int seriesIdx = Array.IndexOf(headers, "series_name");

            if (epIdIdx < 0 || voteKeyIdx < 0) continue;

            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                var cols = line.Split(',');
                if (cols.Length <= voteKeyIdx) continue;

                var epIdStr = epIdIdx >= 0 && epIdIdx < cols.Length ? cols[epIdIdx] : null;
                if (!int.TryParse(epIdStr, out var tvdbEpId)) continue;

                var rating = ParseVoteKeyRating(voteKeyIdx < cols.Length ? cols[voteKeyIdx] : null);
                if (rating == null) continue;

                // Find episode by tvdb episode id
                var ep = db.Episodes.GetAll()
                    .FirstOrDefault(e => e.TvdbEpisodeId == tvdbEpId && e.Source == DataSource.TVTime);
                if (ep != null)
                {
                    ep.Rating = rating;
                    db.Episodes.Update(ep);
                    enriched++;
                }
            }
        }

        progress?.Report($"  Enriched {enriched} episode ratings");
    }

    private static WatchedEpisode? MapEpisode(TrackingRecordV2 r)
    {
        if (string.IsNullOrWhiteSpace(r.SeriesName)) return null;

        // Prefer ep_no (newer data), fall back to episode_number
        var episodeStr = string.IsNullOrWhiteSpace(r.EpisodeNo) ? r.EpisodeNumber : r.EpisodeNo;
        var seasonStr = string.IsNullOrWhiteSpace(r.SeasonNo) ? r.SeasonNumber : r.SeasonNo;

        if (!int.TryParse(episodeStr, out var episodeNum)) return null;
        if (!int.TryParse(seasonStr, out var seasonNum)) return null;

        DateTime? watchedAt = null;

        // Try extracting Unix timestamp from gsi field
        if (!string.IsNullOrWhiteSpace(r.Gsi))
        {
            var match = GsiTimestampRegex().Match(r.Gsi);
            if (match.Success && long.TryParse(match.Groups[1].Value, out var unixTs))
                watchedAt = DateTimeOffset.FromUnixTimeSeconds(unixTs).UtcDateTime;
        }

        // Fall back to created_at
        if (watchedAt == null && DateTime.TryParse(r.CreatedAt, out var dt))
            watchedAt = dt.ToUniversalTime();

        int? tvdbShowId = int.TryParse(r.ShowId, out var sid) ? sid : null;
        int? tvdbEpId = int.TryParse(r.EpId ?? r.EpisodeId, out var eid) ? eid : null;
        int playCount = 1;
        if (int.TryParse(r.RewatchCount, out var rc) && rc > 0)
            playCount = rc + 1;

        int? runtimeMins = null;
        if (int.TryParse(r.Runtime, out var rt) && rt > 0)
            runtimeMins = rt / 60;

        return new WatchedEpisode
        {
            ShowTitle = r.SeriesName,
            ShowTvdbId = tvdbShowId,
            Season = seasonNum,
            Episode = episodeNum,
            TvdbEpisodeId = tvdbEpId,
            WatchedAt = watchedAt,
            PlayCount = playCount,
            RuntimeMinutes = runtimeMins,
            Source = DataSource.TVTime
        };
    }

    private static WatchedMovie? MapMovie(TrackingRecord r)
    {
        if (string.IsNullOrWhiteSpace(r.MovieName)) return null;

        DateTime? watchedAt = null;
        if (DateTime.TryParse(r.WatchDate, out var wd))
            watchedAt = wd.ToUniversalTime();

        int playCount = 1;
        if (int.TryParse(r.RewatchCount, out var rc) && rc > 0)
            playCount = rc + 1;

        return new WatchedMovie
        {
            Title = r.MovieName,
            TvTimeUuid = r.Uuid,
            WatchedAt = watchedAt,
            PlayCount = playCount,
            Source = DataSource.TVTime
        };
    }

    private static Dictionary<string, TvTimeMovieEntry> LoadMovieJsonLookup(string dataPath)
    {
        var lookup = new Dictionary<string, TvTimeMovieEntry>(StringComparer.OrdinalIgnoreCase);

        var files = Directory.GetFiles(dataPath, "movies*.json")
            .OrderBy(f =>
            {
                var stem = Path.GetFileNameWithoutExtension(f);
                return int.TryParse(stem.Replace("movies", ""), out var n) ? n : int.MaxValue;
            });

        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            using var doc = JsonDocument.Parse(stream);

            if (!doc.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("objects", out var objects))
                continue;

            foreach (var obj in objects.EnumerateArray())
            {
                if (!obj.TryGetProperty("uuid", out var uuidEl)) continue;
                var uuid = uuidEl.GetString();
                if (string.IsNullOrEmpty(uuid)) continue;

                if (!obj.TryGetProperty("meta", out var meta)) continue;
                var name = meta.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
                if (string.IsNullOrEmpty(name)) continue;

                int? tvdbId = null;
                if (meta.TryGetProperty("external_sources", out var sources))
                {
                    foreach (var src in sources.EnumerateArray())
                    {
                        if (src.TryGetProperty("source", out var srcEl) && srcEl.GetString() == "tvdb" &&
                            src.TryGetProperty("id", out var idEl) &&
                            int.TryParse(idEl.GetString(), out var parsedId))
                        {
                            tvdbId = parsedId;
                            break;
                        }
                    }
                }

                string? imdbId = null;
                if (meta.TryGetProperty("imdb_id", out var imdbEl))
                    imdbId = imdbEl.GetString()?.Trim();
                if (string.IsNullOrEmpty(imdbId)) imdbId = null;

                int? year = null;
                if (meta.TryGetProperty("first_release_date", out var frd) &&
                    DateTime.TryParse(frd.GetString(), out var frdDt))
                    year = frdDt.Year;

                int? runtimeMins = null;
                if (meta.TryGetProperty("runtime", out var rt) &&
                    rt.ValueKind == JsonValueKind.Number &&
                    rt.TryGetInt32(out var rtSecs) && rtSecs > 0)
                    runtimeMins = rtSecs / 60;

                DateTime? watchedAt = null;
                if (obj.TryGetProperty("watched_at", out var wa) &&
                    DateTime.TryParse(wa.GetString(), out var waDt))
                    watchedAt = waDt.ToUniversalTime();

                var entry = new TvTimeMovieEntry(name, tvdbId, imdbId, year, runtimeMins, watchedAt);

                // "watch" type wins over "follow" type for the same UUID
                var objType = obj.TryGetProperty("type", out var typeEl) ? typeEl.GetString() : null;
                if (objType == "watch" || !lookup.ContainsKey(uuid))
                    lookup[uuid] = entry;
            }
        }

        return lookup;
    }

    private static int? ParseVoteKeyRating(string? voteKey)
    {
        if (string.IsNullOrWhiteSpace(voteKey)) return null;
        var parts = voteKey.Split('-');
        if (parts.Length < 1) return null;
        var lastPart = parts[^1];
        if (!int.TryParse(lastPart, out var raw)) return null;
        if (raw <= 0) return null;
        // TVTime uses 1-30 scale; normalise to 1-10
        var normalised = (int)Math.Round(raw / 3.0);
        return Math.Clamp(normalised, 1, 10);
    }
}

// UUID → enrichment data from TVTime movies*.json files
record TvTimeMovieEntry(string Name, int? TvdbId, string? ImdbId, int? Year, int? RuntimeMinutes, DateTime? WatchedAt);
