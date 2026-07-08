using Spectre.Console;
using Spectre.Console.Cli;
using Trakt.Data;
using Trakt.Data.Models;

namespace Trakt.Client.Commands;

public class StatsCommand(DatabaseContext db) : Command
{
    protected override int Execute(CommandContext context, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine("[bold]Trakt Database Statistics[/]\n");

        var tvMovies = db.Movies.GetBySource(DataSource.TVTime).ToList();
        var trMovies = db.Movies.GetBySource(DataSource.Trakt).ToList();
        var tvEps = db.Episodes.GetBySource(DataSource.TVTime).ToList();
        var trEps = db.Episodes.GetBySource(DataSource.Trakt).ToList();

        int tvShows = tvEps.Select(e => e.ShowTvdbId).Distinct().Count();
        int trShows = trEps.Select(e => e.ShowTvdbId).Distinct().Count();

        int tvMovieRatings = tvMovies.Count(m => m.Rating.HasValue);
        int trMovieRatings = trMovies.Count(m => m.Rating.HasValue);
        int tvEpRatings = tvEps.Count(e => e.Rating.HasValue);
        int trEpRatings = trEps.Count(e => e.Rating.HasValue);

        long tvMovieMins = tvMovies.Sum(m => (long)(m.RuntimeMinutes ?? 0) * m.PlayCount);
        long trMovieMins = trMovies.Sum(m => (long)(m.RuntimeMinutes ?? 0) * m.PlayCount);
        long tvEpMins = tvEps.Sum(e => (long)(e.RuntimeMinutes ?? 0) * e.PlayCount);
        long trEpMins = trEps.Sum(e => (long)(e.RuntimeMinutes ?? 0) * e.PlayCount);

        int tvTotalPlays = tvMovies.Sum(m => m.PlayCount) + tvEps.Sum(e => e.PlayCount);
        int trTotalPlays = trMovies.Sum(m => m.PlayCount) + trEps.Sum(e => e.PlayCount);

        string Diff(int a, int b)
        {
            var d = a - b;
            if (d == 0) return "[grey]0[/]";
            return d > 0 ? $"[green]+{d}[/]" : $"[red]{d}[/]";
        }

        string DiffLong(long a, long b)
        {
            var d = a - b;
            if (d == 0) return "[grey]0[/]";
            return d > 0 ? $"[green]+{d}[/]" : $"[red]{d}[/]";
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn(new TableColumn("[bold]Metric[/]").Width(30))
            .AddColumn(new TableColumn("[bold]TVTime[/]").RightAligned())
            .AddColumn(new TableColumn("[bold]Trakt[/]").RightAligned())
            .AddColumn(new TableColumn("[bold]Diff[/]").RightAligned());

        table.AddRow("Movies watched", tvMovies.Count.ToString(), trMovies.Count.ToString(), Diff(tvMovies.Count, trMovies.Count));
        table.AddRow("Episodes watched", tvEps.Count.ToString(), trEps.Count.ToString(), Diff(tvEps.Count, trEps.Count));
        table.AddRow("Shows tracked", tvShows.ToString(), trShows.ToString(), Diff(tvShows, trShows));
        table.AddEmptyRow();
        table.AddRow("Movie ratings", tvMovieRatings.ToString(), trMovieRatings.ToString(), Diff(tvMovieRatings, trMovieRatings));
        table.AddRow("Episode ratings", tvEpRatings.ToString(), trEpRatings.ToString(), Diff(tvEpRatings, trEpRatings));
        table.AddEmptyRow();
        table.AddRow("Total play events", tvTotalPlays.ToString(), trTotalPlays.ToString(), Diff(tvTotalPlays, trTotalPlays));
        table.AddRow(
            "Watch time (movies, hrs)",
            tvMovieMins > 0 ? $"{tvMovieMins / 60:N0}" : "-",
            trMovieMins > 0 ? $"{trMovieMins / 60:N0}" : "-",
            tvMovieMins > 0 && trMovieMins > 0 ? DiffLong(tvMovieMins / 60, trMovieMins / 60) : "-");
        table.AddRow(
            "Watch time (episodes, hrs)",
            tvEpMins > 0 ? $"{tvEpMins / 60:N0}" : "-",
            trEpMins > 0 ? $"{trEpMins / 60:N0}" : "-",
            tvEpMins > 0 && trEpMins > 0 ? DiffLong(tvEpMins / 60, trEpMins / 60) : "-");

        AnsiConsole.Write(table);

        // Import history
        var runs = db.ImportRuns.FindAll().OrderByDescending(r => r.RunAt).Take(5).ToList();
        if (runs.Count > 0)
        {
            AnsiConsole.MarkupLine("\n[bold]Recent Imports:[/]");
            foreach (var run in runs)
            {
                AnsiConsole.MarkupLine(
                    $"  [grey]{run.RunAt:yyyy-MM-dd HH:mm}[/] [{(run.Source == DataSource.TVTime ? "magenta" : "blue")}]{run.Source}[/] " +
                    $"— {run.MoviesImported} movies, {run.EpisodesImported} episodes");
            }
        }

        return 0;
    }
}
