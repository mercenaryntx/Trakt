using LiteDB;

namespace Trakt.Data.Models;

public class OAuthToken
{
    public ObjectId Id { get; set; } = ObjectId.NewObjectId();
    public string AccessToken { get; set; } = string.Empty;
    public string? RefreshToken { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [BsonIgnore]
    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
}
