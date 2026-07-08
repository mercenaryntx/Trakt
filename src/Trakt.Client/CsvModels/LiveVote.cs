using CsvHelper.Configuration.Attributes;

namespace Trakt.Client.CsvModels;

// ratings-live-votes.csv — movie ratings (episode_id = 0) and episode ratings
public class LiveVote
{
    [Name("episode_id")]
    public string? EpisodeId { get; set; }

    [Name("user_id")]
    public string? UserId { get; set; }

    [Name("movie_name")]
    public string? MovieName { get; set; }

    [Name("vote_key")]
    public string? VoteKey { get; set; }

    [Name("uuid")]
    public string? Uuid { get; set; }
}
