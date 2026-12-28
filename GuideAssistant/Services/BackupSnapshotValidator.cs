using System.IO;
using System.Text.Json;

namespace GuideAssistant.Services;

public sealed class BackupTableData
{
    public List<string> Columns { get; set; } = new();
    public List<List<JsonElement>> Rows { get; set; } = new();
}

public sealed class BackupSnapshot
{
    public string Format { get; set; } = "GuideAssistant.Backup";
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public Dictionary<string, BackupTableData> Tables { get; set; } = new();
}

public static class BackupSnapshotValidator
{
    // Parents precede their children. Only these tables can be read or written by an import.
    public static readonly string[] BackupTables =
        ["games", "game_configs", "bookmark_folders", "tags", "bookmarks",
         "hotkey_profiles", "hotkey_bindings", "window_states", "settings", "video_progress", "game_workspaces"];

    public static object ToSqlValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => DBNull.Value,
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when value.TryGetDouble(out var number) && double.IsFinite(number) => number,
        _ => throw new InvalidDataException("备份包含不支持的数据值。")
    };

    public static void Validate(BackupSnapshot snapshot, IReadOnlyDictionary<string, IReadOnlySet<string>> liveSchema,
        string? expectedDbVersion)
    {
        if (snapshot.Format != "GuideAssistant.Backup" || snapshot.Version != 1 ||
            snapshot.Tables == null || !liveSchema.Keys.ToHashSet().SetEquals(snapshot.Tables.Keys))
            throw new InvalidDataException("不是支持的 GuideAssistant 备份格式。请选择本版本导出的 JSON 文件。");

        foreach (var (table, columns) in liveSchema)
        {
            var data = snapshot.Tables[table];
            if (data?.Columns == null || data.Rows == null || data.Columns.Count != columns.Count ||
                !columns.SetEquals(data.Columns) || data.Columns.Distinct().Count() != columns.Count)
                throw new InvalidDataException("备份的数据结构与当前版本不兼容。");

            foreach (var row in data.Rows)
            {
                if (row == null || row.Count != columns.Count)
                    throw new InvalidDataException("备份中有不完整的数据行。");
                foreach (var cell in row) _ = ToSqlValue(cell);
            }
        }

        const string versionMismatch = "备份的数据库版本与当前版本不一致，请使用相同版本导出的备份。";
        if (!snapshot.Tables.TryGetValue("settings", out var preferences))
            throw new InvalidDataException(versionMismatch);

        var keyIndex = preferences.Columns.IndexOf("key");
        var valueIndex = preferences.Columns.IndexOf("value");
        if (keyIndex < 0 || valueIndex < 0)
            throw new InvalidDataException(versionMismatch);

        var versionRows = preferences.Rows.Where(row => row[keyIndex].ValueKind == JsonValueKind.String &&
            row[keyIndex].GetString() == "db_version").Take(2).ToList();
        if (versionRows.Count != 1 || versionRows[0][valueIndex].ValueKind != JsonValueKind.String ||
            versionRows[0][valueIndex].GetString() != expectedDbVersion)
            throw new InvalidDataException(versionMismatch);
    }
}
