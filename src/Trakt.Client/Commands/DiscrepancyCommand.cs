using System.Text;
using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using Trakt.Data;
using Trakt.Data.Models;

namespace Trakt.Client.Commands;

public class DiscrepancySettings : CommandSettings
{
    [CommandOption("--type <TYPE>")]
    [Description("What to compare: movies, episodes, or all")]
    [DefaultValue("all")]
    public string Type { get; set; } = "all";

    [CommandOption("--limit <N>")]
    [Description("Maximum rows to show in the console (file output is never truncated)")]
    [DefaultValue(50)]
    public int Limit { get; set; } = 50;

    [CommandOption("--output <PATH>")]
    [Description("Write full results to a UTF-8 text file")]
    public string? OutputPath { get; set; }

    [CommandOption("--duplicates")]
    [Description("Show merged duplicate groups in the movie section")]
    public bool ShowDuplicates { get; set; }
}

// ─── Result types ─────────────────────────────────────────────────────────────

record MovieDiscrepancyResult(
    int TvTimeTotal,
    int TvTimeRaw,
    int TraktTotal,
    int TraktRaw,
    int PlexTotal,
    int PlexRaw,
    List<WatchedMovie> OnlyInTvTime,
    List<WatchedMovie> OnlyInTrakt,
    List<WatchedMovie> OnlyInPlex,
    List<(WatchedMovie TvTime, WatchedMovie Trakt)> PlayCountMismatch,
    List<WatchedMovie> MissingRatings,
    List<List<WatchedMovie>> TvTimeDuplicateGroups,
    List<List<WatchedMovie>> TraktDuplicateGroups);

record EpisodeDiscrepancyResult(
    int TvTimeTotal,
    int TraktTotal,
    int PlexTotal,
    List<WatchedEpisode> OnlyInTvTime,
    List<WatchedEpisode> OnlyInTrakt,
    List<WatchedEpisode> OnlyInPlex,
    List<(WatchedEpisode TvTime, WatchedEpisode Trakt)> MultiPlayMismatch,
    int TvTimeRatedCount);

// ─── Command ──────────────────────────────────────────────────────────────────

public class DiscrepancyCommand(DatabaseContext db) : Command<DiscrepancySettings>
{
    protected override int Execute(CommandContext context, DiscrepancySettings settings, CancellationToken cancellationToken)
    {
        var type = settings.Type.ToLowerInvariant();

        MovieDiscrepancyResult? movies = null;
        EpisodeDiscrepancyResult? episodes = null;

        if (type is "movies" or "all")
            movies = ComputeMovies();

        if (type is "episodes" or "all")
            episodes = ComputeEpisodes();

        // Console output
        if (movies != null)
            RenderMoviesToConsole(movies, settings.Limit, settings.ShowDuplicates);

        if (episodes != null)
            RenderEpisodesToConsole(episodes, settings.Limit);

        // File output
        if (settings.OutputPath != null)
        {
            WriteToFile(settings.OutputPath, movies, episodes);
            AnsiConsole.MarkupLine($"\n[green]Results saved to[/] [blue]{settings.OutputPath}[/]");
        }

        return 0;
    }

    // ─── Data computation ──────────────────────────────────────────────────────

    private MovieDiscrepancyResult ComputeMovies()
    {
        var tvtimeRaw = db.Movies.GetBySource(DataSource.TVTime).ToList();
        var traktRaw  = db.Movies.GetBySource(DataSource.Trakt).ToList();

        // Dedup by IMDB ID when available (distinguishes remakes with same title),
        // fall back to normalized title for movies without an IMDB ID.
        var tvtimeGroups = tvtimeRaw.GroupBy(m => m.ImdbId ?? NormalizeTitle(m.Title)).ToList();
        var traktGroups  = traktRaw.GroupBy(m => m.ImdbId ?? NormalizeTitle(m.Title)).ToList();

        var tvtimeMovies = tvtimeGroups
            .Select(g => g.OrderByDescending(m => m.PlayCount).First())
            .ToList();

        var traktMovies = traktGroups
            .Select(g => g.OrderByDescending(m => m.PlayCount).First())
            .ToList();

        var tvtimeDuplicates = tvtimeGroups
            .Where(g => g.Count() > 1)
            .Select(g => g.OrderByDescending(m => m.PlayCount).ToList())
            .ToList();

        var traktDuplicates = traktGroups
            .Where(g => g.Count() > 1)
            .Select(g => g.OrderByDescending(m => m.PlayCount).ToList())
            .ToList();

        // Build ID-based and title-based lookups for Trakt side
        var traktByImdb    = traktMovies.Where(m => m.ImdbId != null)
            .ToDictionary(m => m.ImdbId!, m => m, StringComparer.OrdinalIgnoreCase);
        var traktByTmdb    = traktMovies.Where(m => m.TmdbId.HasValue)
            .ToDictionary(m => m.TmdbId!.Value);
        var traktByTraktId = traktMovies.Where(m => m.TraktId.HasValue)
            .ToDictionary(m => m.TraktId!.Value);
        var traktByTvdb    = traktMovies.Where(m => m.TvdbId.HasValue)
            .ToDictionary(m => m.TvdbId!.Value);
        var traktByTitle   = traktMovies
            .GroupBy(m => NormalizeTitle(m.Title))
            .ToDictionary(g => g.Key, g => g.First());

        var matchedTraktIds = new HashSet<LiteDB.ObjectId>();
        var onlyInTvTime    = new List<WatchedMovie>();
        var playMismatch    = new List<(WatchedMovie TvTime, WatchedMovie Trakt)>();
        var missingRatings  = new List<WatchedMovie>();

        foreach (var tv in tvtimeMovies)
        {
            // Priority: IMDB ID → TMDB ID → Trakt ID → TVDB ID → normalized title
            WatchedMovie? match =
                (tv.ImdbId != null    && traktByImdb.TryGetValue(tv.ImdbId, out var m1))              ? m1 :
                (tv.TmdbId.HasValue   && traktByTmdb.TryGetValue(tv.TmdbId.Value, out var m2))         ? m2 :
                (tv.TraktId.HasValue  && traktByTraktId.TryGetValue(tv.TraktId.Value, out var m3))      ? m3 :
                (tv.TvdbId.HasValue   && traktByTvdb.TryGetValue(tv.TvdbId.Value, out var m5))          ? m5 :
                (traktByTitle.TryGetValue(NormalizeTitle(tv.Title), out var m4))                        ? m4 : null;

            if (match == null)
                onlyInTvTime.Add(tv);
            else
            {
                matchedTraktIds.Add(match.Id);
                if (tv.PlayCount != match.PlayCount)
                    playMismatch.Add((tv, match));
                if (tv.Rating.HasValue && !match.Rating.HasValue)
                    missingRatings.Add(tv);
            }
        }

        var onlyInTrakt = traktMovies.Where(m => !matchedTraktIds.Contains(m.Id)).ToList();

        // ── Plex vs Trakt ──────────────────────────────────────────────────────
        var plexRaw  = db.Movies.GetBySource(DataSource.Plex).ToList();
        var plexGroups  = plexRaw.GroupBy(m => m.ImdbId ?? NormalizeTitle(m.Title)).ToList();
        var plexMovies  = plexGroups.Select(g => g.OrderByDescending(m => m.PlayCount).First()).ToList();

        var onlyInPlex = new List<WatchedMovie>();
        foreach (var plex in plexMovies)
        {
            WatchedMovie? match =
                (plex.ImdbId  != null   && traktByImdb.TryGetValue(plex.ImdbId, out var p1))           ? p1 :
                (plex.TmdbId.HasValue   && traktByTmdb.TryGetValue(plex.TmdbId.Value, out var p2))      ? p2 :
                (plex.TraktId.HasValue  && traktByTraktId.TryGetValue(plex.TraktId.Value, out var p3))   ? p3 :
                (plex.TvdbId.HasValue   && traktByTvdb.TryGetValue(plex.TvdbId.Value, out var p4))       ? p4 :
                (traktByTitle.TryGetValue(NormalizeTitle(plex.Title), out var p5))                        ? p5 : null;

            if (match == null) onlyInPlex.Add(plex);
        }

        return new MovieDiscrepancyResult(
            TvTimeTotal:          tvtimeMovies.Count,
            TvTimeRaw:            tvtimeRaw.Count,
            TraktTotal:           traktMovies.Count,
            TraktRaw:             traktRaw.Count,
            PlexTotal:            plexMovies.Count,
            PlexRaw:              plexRaw.Count,
            OnlyInTvTime:         onlyInTvTime,
            OnlyInTrakt:          onlyInTrakt,
            OnlyInPlex:           onlyInPlex,
            PlayCountMismatch:    playMismatch,
            MissingRatings:       missingRatings,
            TvTimeDuplicateGroups: tvtimeDuplicates,
            TraktDuplicateGroups:  traktDuplicates);
    }

    private EpisodeDiscrepancyResult ComputeEpisodes()
    {
        var tvtimeEps = db.Episodes.GetBySource(DataSource.TVTime)
            .Where(e => e.ShowTvdbId.HasValue)
            .GroupBy(e => $"{e.ShowTvdbId}|{e.Season}|{e.Episode}")
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.PlayCount).First());

        var traktEps = db.Episodes.GetBySource(DataSource.Trakt)
            .Where(e => e.ShowTvdbId.HasValue)
            .GroupBy(e => $"{e.ShowTvdbId}|{e.Season}|{e.Episode}")
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.PlayCount).First());

        var onlyInTvTimeKeys = tvtimeEps.Keys.Except(traktEps.Keys).ToList();
        var onlyInTraktKeys = traktEps.Keys.Except(tvtimeEps.Keys).ToList();
        var inBothKeys = tvtimeEps.Keys.Intersect(traktEps.Keys).ToList();

        var multiPlay = inBothKeys
            .Where(k => tvtimeEps[k].PlayCount > traktEps[k].PlayCount)
            .Select(k => (tvtimeEps[k], traktEps[k]))
            .ToList();

        int ratedCount = db.Episodes.GetRated().Count(e => e.Source == DataSource.TVTime);

        // ── Plex vs Trakt ──────────────────────────────────────────────────────
        // Primary: TVDB-keyed lookup (works once episodes are enriched)
        // Secondary: title-based lookup (works now, no enrichment needed)
        var traktByTitle = traktEps.Values
            .GroupBy(e => $"{NormalizeTitle(e.ShowTitle)}|{e.Season}|{e.Episode}")
            .ToDictionary(g => g.Key, g => g.First());

        var plexEps = db.Episodes.GetBySource(DataSource.Plex)
            .GroupBy(e => $"{NormalizeTitle(e.ShowTitle)}|{e.Season}|{e.Episode}")
            .Select(g => g.OrderByDescending(e => e.PlayCount).First())
            .ToList();

        var onlyInPlex = plexEps.Where(plex =>
        {
            var tvdbKey   = plex.ShowTvdbId.HasValue ? $"{plex.ShowTvdbId}|{plex.Season}|{plex.Episode}" : null;
            var titleKey  = $"{NormalizeTitle(plex.ShowTitle)}|{plex.Season}|{plex.Episode}";
            return (tvdbKey == null || !traktEps.ContainsKey(tvdbKey))
                && !traktByTitle.ContainsKey(titleKey);
        }).ToList();

        return new EpisodeDiscrepancyResult(
            tvtimeEps.Count,
            traktEps.Count,
            plexEps.Count,
            onlyInTvTimeKeys.Select(k => tvtimeEps[k]).ToList(),
            onlyInTraktKeys.Select(k => traktEps[k]).ToList(),
            onlyInPlex,
            multiPlay,
            ratedCount);
    }

    // ─── Console rendering ────────────────────────────────────────────────────

    private static void RenderMoviesToConsole(MovieDiscrepancyResult r, int limit, bool showDuplicates = false)
    {
        AnsiConsole.MarkupLine("\n[bold yellow]── Movie Discrepancies ──[/]");

        if (r.TvTimeTotal == 0 && r.TraktTotal == 0)
        {
            AnsiConsole.MarkupLine("[grey]No movie data found. Run [bold]migrate[/] first.[/]");
            return;
        }

        AnsiConsole.MarkupLine($"TVTime movies: [bold]{r.TvTimeTotal}[/] [grey](imported: {r.TvTimeRaw}, merged: {r.TvTimeRaw - r.TvTimeTotal})[/]");
        AnsiConsole.MarkupLine($"Trakt movies:  [bold]{r.TraktTotal}[/] [grey](imported: {r.TraktRaw}, merged: {r.TraktRaw - r.TraktTotal})[/]");
        if (r.PlexRaw > 0)
            AnsiConsole.MarkupLine($"Plex movies:   [bold]{r.PlexTotal}[/] [grey](imported: {r.PlexRaw}, merged: {r.PlexRaw - r.PlexTotal})[/]");
        AnsiConsole.MarkupLine($"Difference (TVTime vs Trakt): [bold]{Math.Abs(r.TvTimeTotal - r.TraktTotal)}[/]\n");

        if (r.OnlyInTvTime.Count > 0)
        {
            var table = new Table().Title("[red]Only in TVTime[/] (not on Trakt)").AddColumns("Title", "IMDB ID", "Rating");
            foreach (var m in r.OnlyInTvTime.Take(limit))
                table.AddRow(Markup.Escape(m.Title), m.ImdbId ?? "-", m.Rating?.ToString() ?? "-");
            if (r.OnlyInTvTime.Count > limit)
                table.Caption($"...and {r.OnlyInTvTime.Count - limit} more  (use --output to see all)");
            AnsiConsole.Write(table);
        }

        if (r.OnlyInTrakt.Count > 0)
        {
            var table = new Table().Title("[blue]Only in Trakt[/] (not in TVTime)").AddColumns("Title", "Year", "Rating");
            foreach (var m in r.OnlyInTrakt.Take(limit))
                table.AddRow(Markup.Escape(m.Title), m.Year?.ToString() ?? "-", m.Rating?.ToString() ?? "-");
            if (r.OnlyInTrakt.Count > limit)
                table.Caption($"...and {r.OnlyInTrakt.Count - limit} more  (use --output to see all)");
            AnsiConsole.Write(table);
        }

        if (r.PlayCountMismatch.Count > 0)
        {
            var table = new Table().Title("[yellow]Play count mismatch[/]")
                .AddColumns("Title", "TVTime plays", "Trakt plays");
            foreach (var (tv, tr) in r.PlayCountMismatch.Take(limit))
                table.AddRow(Markup.Escape(tv.Title), tv.PlayCount.ToString(), tr.PlayCount.ToString());
            if (r.PlayCountMismatch.Count > limit)
                table.Caption($"...and {r.PlayCountMismatch.Count - limit} more");
            AnsiConsole.Write(table);
        }

        if (r.MissingRatings.Count > 0)
        {
            var table = new Table().Title("[yellow]TVTime rating — no Trakt rating[/]").AddColumns("Title", "Year", "TVTime rating");
            foreach (var m in r.MissingRatings.OrderBy(m => m.Title).Take(limit))
                table.AddRow(Markup.Escape(m.Title), m.Year?.ToString() ?? "-", m.Rating!.Value.ToString());
            if (r.MissingRatings.Count > limit)
                table.Caption($"...and {r.MissingRatings.Count - limit} more  (use --output to see all)");
            AnsiConsole.Write(table);
        }

        if (r.OnlyInPlex.Count > 0)
        {
            var table = new Table().Title("[magenta]Only in Plex[/] (not on Trakt)").AddColumns("Title", "Year", "IMDB ID", "Watched");
            foreach (var m in r.OnlyInPlex.OrderBy(m => m.Title).Take(limit))
                table.AddRow(Markup.Escape(m.Title), m.Year?.ToString() ?? "-", m.ImdbId ?? "-", m.WatchedAt?.ToString("yyyy-MM-dd") ?? "-");
            if (r.OnlyInPlex.Count > limit)
                table.Caption($"...and {r.OnlyInPlex.Count - limit} more  (use --output to see all)");
            AnsiConsole.Write(table);
        }

        if (showDuplicates)
        {
            RenderDuplicateGroups("TVTime", r.TvTimeDuplicateGroups, limit);
            RenderDuplicateGroups("Trakt",  r.TraktDuplicateGroups,  limit);
        }

        if (r.OnlyInTvTime.Count == 0 && r.OnlyInTrakt.Count == 0 && r.PlayCountMismatch.Count == 0 && r.OnlyInPlex.Count == 0)
            AnsiConsole.MarkupLine("[green]No movie discrepancies found.[/]");
    }

    private static void RenderDuplicateGroups(string source, List<List<WatchedMovie>> groups, int limit)
    {
        if (groups.Count == 0) return;

        AnsiConsole.MarkupLine($"\n[bold]Merged duplicate groups — {source}[/] ({groups.Count} groups)");

        int shown = 0;
        foreach (var group in groups)
        {
            if (shown >= limit)
            {
                AnsiConsole.MarkupLine($"[grey]  ...and {groups.Count - shown} more groups  (use --output to see all)[/]");
                break;
            }

            var key = group[0].ImdbId != null
                ? $"[grey]IMDB:[/] {group[0].ImdbId}"
                : $"[grey]title:[/] \"{NormalizeTitle(group[0].Title)}\"";

            AnsiConsole.MarkupLine($"  {key}");
            foreach (var m in group)
            {
                var kept  = m == group[0] ? "[green]kept  [/]" : "[grey]merged[/]";
                var year  = m.Year?.ToString() ?? "----";
                var plays = m.PlayCount == 1 ? "1 play" : $"{m.PlayCount} plays";
                var title = Markup.Escape(m.Title);
                AnsiConsole.MarkupLine($"    {kept}  {title} ({year})  {plays}");
            }

            shown++;
        }
    }

    private static void RenderEpisodesToConsole(EpisodeDiscrepancyResult r, int limit)
    {
        AnsiConsole.MarkupLine("\n[bold yellow]── Episode Discrepancies ──[/]");

        if (r.TvTimeTotal == 0 && r.TraktTotal == 0)
        {
            AnsiConsole.MarkupLine("[grey]No episode data found. Run [bold]migrate[/] first.[/]");
            return;
        }

        AnsiConsole.MarkupLine($"TVTime episodes: [bold]{r.TvTimeTotal}[/]   Trakt episodes: [bold]{r.TraktTotal}[/]");
        if (r.PlexTotal > 0)
            AnsiConsole.MarkupLine($"Plex episodes:   [bold]{r.PlexTotal}[/]");
        AnsiConsole.MarkupLine($"Difference (TVTime vs Trakt): [bold]{Math.Abs(r.TvTimeTotal - r.TraktTotal)}[/]\n");

        if (r.OnlyInTvTime.Count > 0)
        {
            var table = new Table().Title("[red]Only in TVTime[/]").AddColumns("Show", "S", "E", "Rating");
            foreach (var ep in r.OnlyInTvTime.Take(limit))
                table.AddRow(Markup.Escape(ep.ShowTitle), ep.Season.ToString(), ep.Episode.ToString(), ep.Rating?.ToString() ?? "-");
            if (r.OnlyInTvTime.Count > limit)
                table.Caption($"...and {r.OnlyInTvTime.Count - limit} more  (use --output to see all)");
            AnsiConsole.Write(table);
        }

        if (r.OnlyInTrakt.Count > 0)
        {
            var table = new Table().Title("[blue]Only in Trakt[/]").AddColumns("Show", "S", "E");
            foreach (var ep in r.OnlyInTrakt.Take(limit))
                table.AddRow(Markup.Escape(ep.ShowTitle), ep.Season.ToString(), ep.Episode.ToString());
            if (r.OnlyInTrakt.Count > limit)
                table.Caption($"...and {r.OnlyInTrakt.Count - limit} more  (use --output to see all)");
            AnsiConsole.Write(table);
        }

        if (r.MultiPlayMismatch.Count > 0)
        {
            var table = new Table().Title("[yellow]Multi-play mismatch[/] (TVTime > Trakt plays)")
                .AddColumns("Show", "S", "E", "TVTime plays", "Trakt plays");
            foreach (var (tv, tr) in r.MultiPlayMismatch.Take(limit))
                table.AddRow(Markup.Escape(tv.ShowTitle), tv.Season.ToString(), tv.Episode.ToString(),
                    tv.PlayCount.ToString(), tr.PlayCount.ToString());
            if (r.MultiPlayMismatch.Count > limit)
                table.Caption($"...and {r.MultiPlayMismatch.Count - limit} more");
            AnsiConsole.Write(table);
        }

        if (r.OnlyInPlex.Count > 0)
        {
            var table = new Table().Title("[magenta]Only in Plex[/] (not on Trakt)").AddColumns("Show", "S", "E", "Watched");
            foreach (var ep in r.OnlyInPlex.OrderBy(e => e.ShowTitle).ThenBy(e => e.Season).ThenBy(e => e.Episode).Take(limit))
                table.AddRow(Markup.Escape(ep.ShowTitle), ep.Season.ToString(), ep.Episode.ToString(), ep.WatchedAt?.ToString("yyyy-MM-dd") ?? "-");
            if (r.OnlyInPlex.Count > limit)
                table.Caption($"...and {r.OnlyInPlex.Count - limit} more  (use --output to see all)");
            AnsiConsole.Write(table);
        }

        if (r.TvTimeRatedCount > 0)
            AnsiConsole.MarkupLine($"\n[yellow]Episode ratings in TVTime:[/] {r.TvTimeRatedCount} (Trakt has 0 episode ratings)");

        if (r.OnlyInTvTime.Count == 0 && r.OnlyInTrakt.Count == 0 && r.MultiPlayMismatch.Count == 0 && r.OnlyInPlex.Count == 0)
            AnsiConsole.MarkupLine("[green]No episode discrepancies found.[/]");
    }

    // ─── File output ──────────────────────────────────────────────────────────

    private static void WriteToFile(string path, MovieDiscrepancyResult? movies, EpisodeDiscrepancyResult? episodes)
    {
        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        writer.WriteLine($"Trakt / TVTime Discrepancy Report");
        writer.WriteLine($"Generated: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        writer.WriteLine(new string('=', 80));

        if (movies != null)
            WriteMovieSection(writer, movies);

        if (episodes != null)
            WriteEpisodeSection(writer, episodes);
    }

    private static void WriteMovieSection(StreamWriter w, MovieDiscrepancyResult r)
    {
        w.WriteLine();
        w.WriteLine("MOVIES");
        w.WriteLine(new string('-', 80));
        w.WriteLine($"TVTime: {r.TvTimeTotal} (imported: {r.TvTimeRaw}, merged: {r.TvTimeRaw - r.TvTimeTotal})  |  Trakt: {r.TraktTotal} (imported: {r.TraktRaw}, merged: {r.TraktRaw - r.TraktTotal})  |  Difference: {Math.Abs(r.TvTimeTotal - r.TraktTotal)}");
        if (r.PlexRaw > 0)
            w.WriteLine($"Plex:   {r.PlexTotal} (imported: {r.PlexRaw}, merged: {r.PlexRaw - r.PlexTotal})");
        w.WriteLine();

        if (r.OnlyInTvTime.Count > 0)
        {
            w.WriteLine($"Only in TVTime ({r.OnlyInTvTime.Count}):");
            w.WriteLine($"  {"Title",-60}  {"IMDB ID",12}  {"Rating",6}");
            w.WriteLine($"  {new string('-', 60)}  {new string('-', 12)}  {new string('-', 6)}");
            foreach (var m in r.OnlyInTvTime.OrderBy(m => m.Title))
                w.WriteLine($"  {m.Title,-60}  {m.ImdbId ?? "-",12}  {m.Rating?.ToString() ?? "-",6}");
            w.WriteLine();
        }

        if (r.OnlyInTrakt.Count > 0)
        {
            w.WriteLine($"Only in Trakt ({r.OnlyInTrakt.Count}):");
            w.WriteLine($"  {"Title",-60}  {"Year",4}  {"Rating",6}");
            w.WriteLine($"  {new string('-', 60)}  {new string('-', 4)}  {new string('-', 6)}");
            foreach (var m in r.OnlyInTrakt.OrderBy(m => m.Title))
                w.WriteLine($"  {m.Title,-60}  {m.Year?.ToString() ?? "-",4}  {m.Rating?.ToString() ?? "-",6}");
            w.WriteLine();
        }

        if (r.PlayCountMismatch.Count > 0)
        {
            w.WriteLine($"Play count mismatch ({r.PlayCountMismatch.Count}):");
            w.WriteLine($"  {"Title",-60}  {"TVTime",6}  {"Trakt",6}");
            w.WriteLine($"  {new string('-', 60)}  {new string('-', 6)}  {new string('-', 6)}");
            foreach (var (tv, tr) in r.PlayCountMismatch.OrderBy(x => x.TvTime.Title))
                w.WriteLine($"  {tv.Title,-60}  {tv.PlayCount,6}  {tr.PlayCount,6}");
            w.WriteLine();
        }

        if (r.MissingRatings.Count > 0)
        {
            w.WriteLine($"TVTime rating — no Trakt rating ({r.MissingRatings.Count}):");
            w.WriteLine($"  {"Title",-60}  {"Year",4}  {"Rating",6}");
            w.WriteLine($"  {new string('-', 60)}  {new string('-', 4)}  {new string('-', 6)}");
            foreach (var m in r.MissingRatings.OrderBy(m => m.Title))
                w.WriteLine($"  {m.Title,-60}  {m.Year?.ToString() ?? "-",4}  {m.Rating!.Value,6}");
            w.WriteLine();
        }

        if (r.OnlyInPlex.Count > 0)
        {
            w.WriteLine($"Only in Plex — not on Trakt ({r.OnlyInPlex.Count}):");
            w.WriteLine($"  {"Title",-60}  {"Year",4}  {"IMDB ID",12}  {"Watched",10}");
            w.WriteLine($"  {new string('-', 60)}  {new string('-', 4)}  {new string('-', 12)}  {new string('-', 10)}");
            foreach (var m in r.OnlyInPlex.OrderBy(m => m.Title))
                w.WriteLine($"  {m.Title,-60}  {m.Year?.ToString() ?? "-",4}  {m.ImdbId ?? "-",12}  {m.WatchedAt?.ToString("yyyy-MM-dd") ?? "-",10}");
            w.WriteLine();
        }

        WriteDuplicateGroupsSection(w, "TVTime", r.TvTimeDuplicateGroups);
        WriteDuplicateGroupsSection(w, "Trakt",  r.TraktDuplicateGroups);
    }

    private static void WriteDuplicateGroupsSection(StreamWriter w, string source, List<List<WatchedMovie>> groups)
    {
        if (groups.Count == 0) return;

        w.WriteLine($"Merged duplicate groups — {source} ({groups.Count} groups):");
        foreach (var group in groups)
        {
            var key = group[0].ImdbId != null
                ? $"IMDB: {group[0].ImdbId}"
                : $"title: \"{NormalizeTitle(group[0].Title)}\"";
            w.WriteLine($"  [{key}]");
            foreach (var m in group)
            {
                var kept  = m == group[0] ? "kept  " : "merged";
                var year  = m.Year?.ToString() ?? "----";
                var plays = m.PlayCount == 1 ? "1 play" : $"{m.PlayCount} plays";
                w.WriteLine($"    {kept}  {m.Title,-55}  ({year})  {plays}");
            }
        }
        w.WriteLine();
    }

    private static void WriteEpisodeSection(StreamWriter w, EpisodeDiscrepancyResult r)
    {
        w.WriteLine();
        w.WriteLine("EPISODES");
        w.WriteLine(new string('-', 80));
        w.WriteLine($"TVTime: {r.TvTimeTotal}  |  Trakt: {r.TraktTotal}  |  Difference: {Math.Abs(r.TvTimeTotal - r.TraktTotal)}");
        if (r.PlexTotal > 0)
            w.WriteLine($"Plex:   {r.PlexTotal}");
        w.WriteLine();

        if (r.OnlyInTvTime.Count > 0)
        {
            w.WriteLine($"Only in TVTime ({r.OnlyInTvTime.Count}):");
            w.WriteLine($"  {"Show",-45}  {"S",3}  {"E",3}  {"Rating",6}");
            w.WriteLine($"  {new string('-', 45)}  {new string('-', 3)}  {new string('-', 3)}  {new string('-', 6)}");
            foreach (var ep in r.OnlyInTvTime.OrderBy(e => e.ShowTitle).ThenBy(e => e.Season).ThenBy(e => e.Episode))
                w.WriteLine($"  {ep.ShowTitle,-45}  {ep.Season,3}  {ep.Episode,3}  {ep.Rating?.ToString() ?? "-",6}");
            w.WriteLine();
        }

        if (r.OnlyInTrakt.Count > 0)
        {
            w.WriteLine($"Only in Trakt ({r.OnlyInTrakt.Count}):");
            w.WriteLine($"  {"Show",-45}  {"S",3}  {"E",3}");
            w.WriteLine($"  {new string('-', 45)}  {new string('-', 3)}  {new string('-', 3)}");
            foreach (var ep in r.OnlyInTrakt.OrderBy(e => e.ShowTitle).ThenBy(e => e.Season).ThenBy(e => e.Episode))
                w.WriteLine($"  {ep.ShowTitle,-45}  {ep.Season,3}  {ep.Episode,3}");
            w.WriteLine();
        }

        if (r.MultiPlayMismatch.Count > 0)
        {
            w.WriteLine($"Multi-play mismatch — TVTime plays > Trakt plays ({r.MultiPlayMismatch.Count}):");
            w.WriteLine($"  {"Show",-45}  {"S",3}  {"E",3}  {"TVTime",6}  {"Trakt",6}");
            w.WriteLine($"  {new string('-', 45)}  {new string('-', 3)}  {new string('-', 3)}  {new string('-', 6)}  {new string('-', 6)}");
            foreach (var (tv, tr) in r.MultiPlayMismatch.OrderBy(x => x.TvTime.ShowTitle))
                w.WriteLine($"  {tv.ShowTitle,-45}  {tv.Season,3}  {tv.Episode,3}  {tv.PlayCount,6}  {tr.PlayCount,6}");
            w.WriteLine();
        }

        if (r.OnlyInPlex.Count > 0)
        {
            w.WriteLine($"Only in Plex — not on Trakt ({r.OnlyInPlex.Count}):");
            w.WriteLine($"  {"Show",-45}  {"S",3}  {"E",3}  {"Watched",10}");
            w.WriteLine($"  {new string('-', 45)}  {new string('-', 3)}  {new string('-', 3)}  {new string('-', 10)}");
            foreach (var ep in r.OnlyInPlex.OrderBy(e => e.ShowTitle).ThenBy(e => e.Season).ThenBy(e => e.Episode))
                w.WriteLine($"  {ep.ShowTitle,-45}  {ep.Season,3}  {ep.Episode,3}  {ep.WatchedAt?.ToString("yyyy-MM-dd") ?? "-",10}");
            w.WriteLine();
        }

        if (r.TvTimeRatedCount > 0)
            w.WriteLine($"Episode ratings in TVTime: {r.TvTimeRatedCount}  (Trakt has 0 episode ratings)");
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static string NormalizeTitle(string title) =>
        title.ToLowerInvariant().Trim().Replace("  ", " ");
}
