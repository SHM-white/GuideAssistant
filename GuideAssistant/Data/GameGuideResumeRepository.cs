using Dapper;

namespace GuideAssistant.Data;

public sealed class GameGuideResume
{
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public int Seconds { get; set; }
}

public sealed class GameGuideResumeRepository(Database database)
{
    public GameGuideResume? Read(int gameId)
    {
        using var connection = database.CreateConnection();
        return connection.QuerySingleOrDefault<GameGuideResume>(
            "SELECT url AS Url, title AS Title, seconds AS Seconds FROM game_guide_resume WHERE game_config_id = @gameId",
            new { gameId });
    }

    public bool Save(int gameId, GameGuideResume position)
    {
        using var connection = database.CreateConnection();
        return connection.Execute(@"
            INSERT INTO game_guide_resume (game_config_id, url, title, seconds)
            SELECT @gameId, @Url, @Title, @Seconds FROM game_configs WHERE id = @gameId
            ON CONFLICT(game_config_id) DO UPDATE
            SET url=excluded.url, title=excluded.title, seconds=excluded.seconds",
            new { gameId, position.Url, position.Title, position.Seconds }) == 1;
    }

    // Don't replace a different resume point written while this tab was open.
    public bool Advance(int gameId, GameGuideResume previous, GameGuideResume position)
    {
        using var connection = database.CreateConnection();
        return connection.Execute(@"
            UPDATE game_guide_resume SET url=@Url, title=@Title, seconds=@Seconds
            WHERE game_config_id=@gameId AND url=@previousUrl AND seconds=@previousSeconds",
            new { gameId, position.Url, position.Title, position.Seconds,
                previousUrl = previous.Url, previousSeconds = previous.Seconds }) == 1;
    }
}
