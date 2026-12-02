using Dapper;

namespace GuideAssistant.Data;

public sealed class PreferenceRepository(Database db)
{
    public string? Read(string key)
    {
        using var conn = db.CreateConnection();
        return conn.QuerySingleOrDefault<string>("SELECT value FROM settings WHERE key=@key", new { key });
    }

    public void Save(string key, string value)
    {
        using var conn = db.CreateConnection();
        conn.Execute(@"INSERT INTO settings (key, value) VALUES (@key, @value)
            ON CONFLICT(key) DO UPDATE SET value=excluded.value", new { key, value });
    }
}
