using System.Globalization;
using Dapper;
using GuideAssistant.Data;

namespace GuideAssistant.Services;

/// <summary>Shared preference store. Existing repositories retain ownership of structured data.</summary>
public sealed class SettingsService(Database database)
{
    public bool GetBoolean(string key, bool fallback = false) =>
        bool.TryParse(Get(key), out var value) ? value : fallback;

    public double GetOpacity(double fallback) =>
        double.TryParse(Get("display.opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
        && double.IsFinite(value) ? Math.Clamp(value, 0.1, 1.0) : fallback;

    public string? Get(string key)
    {
        using var connection = database.CreateConnection();
        return connection.QuerySingleOrDefault<string>("SELECT value FROM settings WHERE key=@key", new { key });
    }

    public void Set(string key, bool value) => Set(key, value.ToString());
    public void SetOpacity(double value) => Set("display.opacity", value.ToString(CultureInfo.InvariantCulture));

    public void Set(string key, string value)
    {
        using var connection = database.CreateConnection();
        connection.Execute("INSERT INTO settings(key, value) VALUES(@key, @value) " +
            "ON CONFLICT(key) DO UPDATE SET value=excluded.value", new { key, value });
    }
}
