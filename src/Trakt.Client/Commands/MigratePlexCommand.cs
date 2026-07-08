using Spectre.Console;
using Spectre.Console.Cli;
using System.ComponentModel;
using Trakt.Client.Services;

namespace Trakt.Client.Commands;

public class MigratePlexSettings : CommandSettings
{
    [CommandOption("--token <TOKEN>")]
    [Description("Plex authentication token (value of the x-plex-token header)")]
    public string Token { get; set; } = string.Empty;

    [CommandOption("--uuid <UUID>")]
    [Description("Plex user UUID (visible in the community.plex.tv API requests)")]
    public string Uuid { get; set; } = string.Empty;

    public override ValidationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(Token)) return ValidationResult.Error("--token is required");
        if (string.IsNullOrWhiteSpace(Uuid))  return ValidationResult.Error("--uuid is required");
        return ValidationResult.Success();
    }
}

public class MigratePlexCommand(PlexImportService importer)
    : AsyncCommand<MigratePlexSettings>
{
    protected override async Task<int> ExecuteAsync(
        CommandContext context, MigratePlexSettings settings, CancellationToken cancellationToken)
    {
        AnsiConsole.MarkupLine("[bold]Importing Plex watch history...[/]");

        int movies = 0, episodes = 0;

        try
        {
            await AnsiConsole.Progress()
                .Columns(
                    new TaskDescriptionColumn(),
                    new ProgressBarColumn(),
                    new SpinnerColumn())
                .StartAsync(async ctx =>
                {
                    var task = ctx.AddTask("Connecting...", maxValue: 100);

                    var progress = new Progress<string>(msg =>
                    {
                        task.Description = msg;
                        task.Increment(1);
                    });

                    (movies, episodes) = await importer.ImportAsync(
                        settings.Token, settings.Uuid, progress, cancellationToken);

                    task.Value = 100;
                });
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"\n[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }

        AnsiConsole.MarkupLine(
            $"\n[green]Done![/] Imported [bold]{movies}[/] movies and [bold]{episodes}[/] episodes from Plex.");
        return 0;
    }
}
