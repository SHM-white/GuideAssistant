using Dapper;

namespace GuideAssistant.Data;

public class VideoProgressRecord
{
    public string VideoKey { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Title { get; set; }
    public double PositionSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public string UpdatedAt { get; set; } = "";
}

public class GameWorkspaceRecord
{
    public int GameConfigId { get; set; }
    public double? MainX { get; set; }
    public double? MainY { get; set; }
    public double? MainWidth { get; set; }
    public double? MainHeight { get; set; }
    public double? Opacity { get; set; }
    public double? ToolbarX { get; set; }
    public double? ToolbarY { get; set; }
    public double? ToolbarWidth { get; set; }
    public double? ToolbarHeight { get; set; }
    public string? LastUrl { get; set; }
    public string UpdatedAt { get; set; } = "";
}

public class WorkspaceRepository(Database db)
{
    public VideoProgressRecord? GetVideoProgress(string videoKey)
    {
        using var conn = db.CreateConnection();
        return conn.QuerySingleOrDefault<VideoProgressRecord>(@"
            SELECT video_key AS VideoKey, url AS Url, title AS Title,
                   position_seconds AS PositionSeconds, duration_seconds AS DurationSeconds, updated_at AS UpdatedAt
            FROM video_progress WHERE video_key = @VideoKey", new { VideoKey = videoKey });
    }

    public void UpsertVideoProgress(VideoProgressRecord record)
    {
        using var conn = db.CreateConnection();
        conn.Execute(@"
            INSERT INTO video_progress (video_key, url, title, position_seconds, duration_seconds, updated_at)
            VALUES (@VideoKey, @Url, @Title, @PositionSeconds, @DurationSeconds, @UpdatedAt)
            ON CONFLICT(video_key) DO UPDATE SET
                url = excluded.url,
                title = excluded.title,
                position_seconds = excluded.position_seconds,
                duration_seconds = excluded.duration_seconds,
                updated_at = excluded.updated_at", record);
    }

    public void DeleteVideoProgress(string videoKey)
    {
        using var conn = db.CreateConnection();
        conn.Execute("DELETE FROM video_progress WHERE video_key = @VideoKey", new { VideoKey = videoKey });
    }

    public GameWorkspaceRecord? GetGameWorkspace(int gameConfigId)
    {
        using var conn = db.CreateConnection();
        return conn.QuerySingleOrDefault<GameWorkspaceRecord>(@"
            SELECT game_config_id AS GameConfigId, main_x AS MainX, main_y AS MainY,
                   main_width AS MainWidth, main_height AS MainHeight, opacity AS Opacity,
                   toolbar_x AS ToolbarX, toolbar_y AS ToolbarY,
                   toolbar_width AS ToolbarWidth, toolbar_height AS ToolbarHeight,
                   last_url AS LastUrl, updated_at AS UpdatedAt
            FROM game_workspaces WHERE game_config_id = @GameConfigId", new { GameConfigId = gameConfigId });
    }

    public void UpsertGameWorkspace(GameWorkspaceRecord record)
    {
        using var conn = db.CreateConnection();
        conn.Execute(@"
            INSERT INTO game_workspaces (game_config_id, main_x, main_y, main_width, main_height, opacity,
                                         toolbar_x, toolbar_y, toolbar_width, toolbar_height, last_url, updated_at)
            VALUES (@GameConfigId, @MainX, @MainY, @MainWidth, @MainHeight, @Opacity,
                    @ToolbarX, @ToolbarY, @ToolbarWidth, @ToolbarHeight, @LastUrl, @UpdatedAt)
            ON CONFLICT(game_config_id) DO UPDATE SET
                main_x = excluded.main_x,
                main_y = excluded.main_y,
                main_width = excluded.main_width,
                main_height = excluded.main_height,
                opacity = excluded.opacity,
                toolbar_x = excluded.toolbar_x,
                toolbar_y = excluded.toolbar_y,
                toolbar_width = excluded.toolbar_width,
                toolbar_height = excluded.toolbar_height,
                last_url = excluded.last_url,
                updated_at = excluded.updated_at", record);
    }
}
