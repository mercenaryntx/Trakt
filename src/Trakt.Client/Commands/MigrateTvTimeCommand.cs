using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using Trakt.Client.Services;
using Trakt.Data;

namespace Trakt.Client.Commands;

public class MigrateTvTimeSettings : CommandSettings
{
    [CommandOption("--data <PATH>")]
    [Description("Path to the TVTime data export directory")]
    [DefaultValue("./data/tvtime")]
    public string DataPath { get; set; } = "./data/tvtime";
}

public class MigrateTvTimeCommand(TvTimeImportService importer)
    : AsyncCommand<MigrateTvTimeSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, MigrateTvTimeSettings settings, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(settings.DataPath);
        if (!Directory.Exists(path))
        {
            AnsiConsole.MarkupLine($"[red]Directory not found:[/] {path}");
            return 1;
        }

        AnsiConsole.MarkupLine($"[bold]Importing TVTime data from[/] [blue]{path}[/]");

        int movies = 0, episodes = 0;
        List<string> noImdbId = [];

        await AnsiConsole.Progress()
            .Columns(
                new TaskDescriptionColumn(),
                new ProgressBarColumn(),
                new SpinnerColumn())
            .StartAsync(async ctx =>
            {
                var task = ctx.AddTask("Importing...", maxValue: 100);

                var progress = new Progress<string>(msg =>
                {
                    task.Description = msg;
                    task.Increment(5);
                });

                (movies, episodes, noImdbId) = await importer.ImportAsync(path, progress);
                task.Value = 100;
            });

        AnsiConsole.MarkupLine($"\n[green]Done![/] Imported [bold]{movies}[/] movies and [bold]{episodes}[/] episodes from TVTime.");

        if (noImdbId.Count > 0)
        {
            AnsiConsole.MarkupLine($"\n[yellow]Movies with no IMDB ID found:[/] [bold]{noImdbId.Count}[/]");
            foreach (var entry in noImdbId)
                AnsiConsole.MarkupLine($"  [grey]·[/] {Markup.Escape(entry)}");
        }
        return 0;
    }
}
