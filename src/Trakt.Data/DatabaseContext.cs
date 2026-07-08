using LiteDB;
using Trakt.Data.Models;
using Trakt.Data.Repositories;

namespace Trakt.Data;

public sealed class DatabaseContext : IDisposable
{
    private readonly LiteDatabase _db;

    public WatchedMovieRepository Movies { get; }
    public WatchedEpisodeRepository Episodes { get; }
    public ILiteCollection<ImportRun> ImportRuns { get; }
    public ILiteCollection<OAuthToken> OAuthTokens { get; }

    public DatabaseContext(string path)
    {
        _db = new LiteDatabase(path);
        Movies = new WatchedMovieRepository(_db);
        Episodes = new WatchedEpisodeRepository(_db);
        ImportRuns = _db.GetCollection<ImportRun>("import_runs");
        OAuthTokens = _db.GetCollection<OAuthToken>("oauth_tokens");
    }

    public OAuthToken? GetCurrentToken() =>
        OAuthTokens.FindOne(x => x.ExpiresAt > DateTime.UtcNow);

    public void SaveToken(string accessToken, string? refreshToken, int expiresInSeconds)
    {
        OAuthTokens.DeleteAll();
        OAuthTokens.Insert(new OAuthToken
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresAt = DateTime.UtcNow.AddSeconds(expiresInSeconds)
        });
    }

    public void Dispose() => _db.Dispose();
}
