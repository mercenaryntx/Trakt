using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using Trakt.Client.Services;
using Trakt.Data;

namespace Trakt.Client.Commands;

public class MigrateTraktSettings : CommandSettings
{
    [CommandOption("--data <PATH>")]
    [Description("Path to the Trakt data export directory")]
    [DefaultValue("./data/trakt")]
    public string DataPath { get; set; } = "./data/trakt";
}

public class MigrateTraktCommand(TraktImportService importer)
    : AsyncCommand<MigrateTraktSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, MigrateTraktSettings settings, CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(settings.DataPath);
        if (!Directory.Exists(path))
        {
            AnsiConsole.MarkupLine($"[red]Directory not found:[/] {path}");
            return 1;
        }

        AnsiConsole.MarkupLine($"[bold]Importing Trakt data from[/] [blue]{path}[/]");

        (int movies, int episodes) = (0, 0);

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

                (movies, episodes) = await importer.ImportAsync(path, progress);
                task.Value = 100;
            });

        AnsiConsole.MarkupLine($"\n[green]Done![/] Imported [bold]{movies}[/] movies and [bold]{episodes}[/] episodes from Trakt.");
        return 0;
    }
}
