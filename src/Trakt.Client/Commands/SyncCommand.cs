using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using Trakt.Client.Services;
using Trakt.Data;
using Trakt.Data.Models;

namespace Trakt.Client.Commands;

public class SyncSettings : CommandSettings
{
    [CommandOption("--dry-run")]
    [Description("Show what would be synced without making API calls")]
    public bool DryRun { get; set; }

    [CommandOption("--type <TYPE>")]
    [Description("Sync movies, episodes, or all")]
    [DefaultValue("all")]
    public string Type { get; set; } = "all";
}

public class SyncCommand(DatabaseContext db, TraktApiService api) : AsyncCommand<SyncSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, SyncSettings settings, CancellationToken cancellationToken)
    {
        if (settings.DryRun)
            AnsiConsole.MarkupLine("[yellow]DRY RUN — no changes will be made to Trakt[/]\n");

        // Authenticate
        if (!settings.DryRun)
        {
            if (!api.TryLoadStoredToken())
            {
                AnsiConsole.MarkupLine("[bold]Authenticating with Trakt...[/]");
                var deviceCode = await api.RequestDeviceCodeAsync();
                AnsiConsole.MarkupLine($"\nVisit [blue]{deviceCode.VerificationUrl}[/] and enter code: [bold green]{deviceCode.UserCode}[/]\n");

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(deviceCode.ExpiresIn));
                AnsiConsole.MarkupLine("Waiting for authorization...");
                var success = await api.PollForTokenAsync(deviceCode.DeviceCode, deviceCode.Interval, cts.Token);

                if (!success)
                {
                    AnsiConsole.MarkupLine("[red]Authorization failed or timed out.[/]");
                    return 1;
                }

                AnsiConsole.MarkupLine("[green]Authorized![/]\n");
            }
            else
            {
                AnsiConsole.MarkupLine("[green]Using stored token.[/]\n");
            }
        }

        var type = settings.Type.ToLowerInvariant();

        if (type is "movies" or "all")
            await SyncMoviesAsync(settings.DryRun);

        if (type is "episodes" or "all")
            await SyncEpisodesAsync(settings.DryRun);

        return 0;
    }

    private async Task SyncMoviesAsync(bool dryRun)
    {
        AnsiConsole.MarkupLine("[bold]Finding movies to sync...[/]");

        var tvtimeMovies = db.Movies.GetBySource(DataSource.TVTime)
            .GroupBy(m => NormalizeTitle(m.Title))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.PlayCount).First());
        var traktMovies = db.Movies.GetBySource(DataSource.Trakt)
            .ToHashSet(m => NormalizeTitle(m.Title));

        var toSync = tvtimeMovies
            .Where(kv => !traktMovies.Contains(kv.Key) && !kv.Value.SyncedToTrakt)
            .Select(kv => kv.Value)
            .ToList();

        if (toSync.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]All TVTime movies already in Trakt.[/]\n");
            return;
        }

        AnsiConsole.MarkupLine($"Movies to sync: [bold]{toSync.Count}[/]");

        var result = await api.SyncMoviesAsync(toSync, dryRun);
        AnsiConsole.MarkupLine($"  [green]Added:[/] {result.Added.Movies}   [red]Not found:[/] {result.NotFound.Movies.Count}\n");

        if (!dryRun)
        {
            foreach (var m in toSync)
            {
                db.Movies.MarkSynced(m.Id);
            }
        }
    }

    private async Task SyncEpisodesAsync(bool dryRun)
    {
        AnsiConsole.MarkupLine("[bold]Finding episodes to sync...[/]");

        var tvtimeEps = db.Episodes.GetBySource(DataSource.TVTime)
            .Where(e => e.ShowTvdbId.HasValue)
            .ToDictionary(e => $"{e.ShowTvdbId}|{e.Season}|{e.Episode}");

        var traktEps = db.Episodes.GetBySource(DataSource.Trakt)
            .Where(e => e.ShowTvdbId.HasValue)
            .ToHashSet(e => $"{e.ShowTvdbId}|{e.Season}|{e.Episode}");

        var toSync = tvtimeEps
            .Where(kv => !traktEps.Contains(kv.Key) && !kv.Value.SyncedToTrakt)
            .Select(kv => kv.Value)
            .ToList();

        if (toSync.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]All TVTime episodes already in Trakt.[/]\n");
            return;
        }

        AnsiConsole.MarkupLine($"Episodes to sync: [bold]{toSync.Count}[/]");

        var result = await api.SyncEpisodesAsync(toSync, dryRun);
        AnsiConsole.MarkupLine($"  [green]Added:[/] {result.Added.Episodes}\n");

        if (!dryRun)
        {
            foreach (var ep in toSync)
            {
                db.Episodes.MarkSynced(ep.Id);
            }
        }
    }

    private static string NormalizeTitle(string title) =>
        title.ToLowerInvariant().Trim();
}

// Extension helper
file static class Extensions
{
    public static HashSet<TKey> ToHashSet<T, TKey>(this IEnumerable<T> source, Func<T, TKey> keySelector)
        where TKey : notnull
    {
        var set = new HashSet<TKey>();
        foreach (var item in source) set.Add(keySelector(item));
        return set;
    }
}
