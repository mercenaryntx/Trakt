using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Cli;
using Trakt.Client.Commands;
using Trakt.Client.Services;
using Trakt.Data;

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddUserSecrets<Program>(optional: true)
    .AddEnvironmentVariables()
    .Build();

var dbPath = configuration["Database:Path"] ?? "./trakt.db";
var db = new DatabaseContext(dbPath);

var services = new ServiceCollection();
services.AddSingleton(db);
services.AddSingleton<TvTimeImportService>();
services.AddSingleton<TraktImportService>();
services.AddSingleton<PlexImportService>();

var apiConfig = new TraktApiConfig(
    ClientId: configuration["Trakt:ClientId"] ?? string.Empty,
    ClientSecret: configuration["Trakt:ClientSecret"] ?? string.Empty,
    ApiBaseUrl: configuration["Trakt:ApiBaseUrl"] ?? "https://api.trakt.tv");

services.AddSingleton(apiConfig);
services.AddHttpClient<TraktApiService>((sp, client) =>
{
    var cfg = sp.GetRequiredService<TraktApiConfig>();
    client.BaseAddress = new Uri(cfg.ApiBaseUrl);
    client.DefaultRequestHeaders.Add("trakt-api-version", "2");
    client.DefaultRequestHeaders.Add("trakt-api-key", cfg.ClientId);
});

var tvdbConfig = new TvdbApiConfig(
    ApiKey: configuration["Tvdb:ApiKey"] ?? string.Empty,
    ApiBaseUrl: configuration["Tvdb:ApiBaseUrl"] ?? "https://api4.thetvdb.com/v4");

services.AddSingleton(tvdbConfig);
services.AddHttpClient<TvdbApiService>((sp, client) =>
{
    var cfg = sp.GetRequiredService<TvdbApiConfig>();
    // Trailing slash is required: HttpClient drops the path segment of BaseAddress when
    // the relative path starts with '/', so "https://host/v4" + "/login" → "https://host/login".
    // With trailing slash + no leading slash on paths, "https://host/v4/" + "login" → correct.
    client.BaseAddress = new Uri(cfg.ApiBaseUrl.TrimEnd('/') + '/');
});

// PlexApiService builds its own absolute URL per request (single endpoint, token is per-call)
services.AddHttpClient<PlexApiService>();

var serviceProvider = services.BuildServiceProvider();

var app = new CommandApp(new TypeRegistrar(serviceProvider));

app.Configure(config =>
{
    config.SetApplicationName("trakt");
    config.AddBranch("migrate", migrate =>
    {
        migrate.SetDescription("Import watch data from an export");
        migrate.AddCommand<MigrateTvTimeCommand>("tvtime")
            .WithDescription("Import TVTime GDPR export (CSV files)")
            .WithExample("migrate", "tvtime", "--data", "./data/tvtime");
        migrate.AddCommand<MigrateTraktCommand>("trakt")
            .WithDescription("Import Trakt export (JSON files)")
            .WithExample("migrate", "trakt", "--data", "./data/trakt");
        migrate.AddCommand<MigratePlexCommand>("plex")
            .WithDescription("Import Plex watch history via the community API")
            .WithExample("migrate", "plex", "--token", "xJSSqzde4UuHbAPfDHGr");
    });

    config.AddCommand<DiscrepancyCommand>("discrepancy")
        .WithDescription("Find differences between TVTime and Trakt data")
        .WithExample("discrepancy", "--type", "movies")
        .WithExample("discrepancy", "--type", "episodes");

    config.AddCommand<SyncCommand>("sync")
        .WithDescription("Push missing items to Trakt via the API")
        .WithExample("sync", "--dry-run")
        .WithExample("sync", "--type", "movies");

    config.AddCommand<StatsCommand>("stats")
        .WithDescription("Show statistics for imported data");
});

return await app.RunAsync(args);

// ─── Spectre.Console.Cli DI adapter ──────────────────────────────────────────

sealed class TypeRegistrar(IServiceProvider provider) : ITypeRegistrar
{
    public ITypeResolver Build() => new TypeResolver(provider);
    public void Register(Type service, Type implementation) { }
    public void RegisterInstance(Type service, object implementation) { }
    public void RegisterLazy(Type service, Func<object> factory) { }
}

sealed class TypeResolver(IServiceProvider provider) : ITypeResolver
{
    public object? Resolve(Type? type) =>
        type == null ? null : provider.GetService(type) ?? ActivatorUtilities.CreateInstance(provider, type);
}
