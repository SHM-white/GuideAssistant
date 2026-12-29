using System.IO;
using System.Text.Json;
using GuideAssistant.Data;
using Microsoft.Data.Sqlite;
using Serilog;
using Path = System.IO.Path;

namespace GuideAssistant.Services;

/// <summary>Versioned data snapshots; restore happens before any repositories populate their caches.</summary>
public sealed class DataBackupService(Database database, SettingsService settings)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const long MaxImportBytes = 32 * 1024 * 1024;
    public string BackupDirectory => Path.Combine(database.DataDirectory, "backups");
    private string PendingPath => Path.Combine(database.DataDirectory, "pending-import.json");
    public bool HasPendingImport => File.Exists(PendingPath);
    public string? StartupNotice { get; private set; }
    public bool AutoBackupEnabled
    {
        get => settings.GetBoolean("backup.enabled", true);
        set => settings.Set("backup.enabled", value);
    }

    public void Export(string path)
    {
        var snapshot = new BackupSnapshot();
        using var connection = database.CreateConnection();
        using var transaction = connection.BeginTransaction();
        foreach (var table in BackupSnapshotValidator.BackupTables)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"SELECT * FROM [{table}]";
            using var reader = command.ExecuteReader();
            var data = new BackupTableData();
            for (var i = 0; i < reader.FieldCount; i++) data.Columns.Add(reader.GetName(i));
            while (reader.Read())
            {
                var row = new List<JsonElement>();
                for (var i = 0; i < reader.FieldCount; i++)
                    row.Add(JsonSerializer.SerializeToElement(reader.IsDBNull(i) ? null : reader.GetValue(i)));
                data.Rows.Add(row);
            }
            snapshot.Tables.Add(table, data);
        }
        transaction.Commit();
        WriteSnapshot(path, snapshot);
    }

    public BackupSnapshot ValidateSnapshot(string path)
    {
        var snapshot = ReadSnapshot(path);
        Validate(snapshot);
        return snapshot;
    }

    public void PrepareImport(string path)
    {
        var snapshot = ValidateSnapshot(path);
        WriteSnapshot(PendingPath, snapshot);
    }

    public void CancelImport() => File.Delete(PendingPath);

    public void Initialize()
    {
        if (HasPendingImport) ApplyPendingImport();
        if (!AutoBackupEnabled) return;
        try
        {
            Directory.CreateDirectory(BackupDirectory);
            var path = Path.Combine(BackupDirectory, $"auto-{DateTime.Now:yyyy-MM-dd}.json");
            if (!File.Exists(path)) Export(path);
            foreach (var old in Directory.GetFiles(BackupDirectory, "auto-????-??-??.json")
                         .OrderByDescending(Path.GetFileName).Skip(7))
                File.Delete(old);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Automatic data backup failed");
            StartupNotice = (StartupNotice is null ? "" : StartupNotice + "\n") + "自动备份失败，请检查数据目录的空间和写入权限。";
        }
    }

    private void ApplyPendingImport()
    {
        string? processingPath = null;
        try
        {
            var snapshot = ReadSnapshot(PendingPath);
            Validate(snapshot);
            Directory.CreateDirectory(BackupDirectory);
            var previousPath = Path.Combine(BackupDirectory, $"before-import-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
            Export(previousPath); // Failure must prevent replacement of current data.
            processingPath = Path.Combine(BackupDirectory, $"import-{Guid.NewGuid():N}.json");
            File.Move(PendingPath, processingPath);

            using var connection = database.CreateConnection();
            using var transaction = connection.BeginTransaction();
            foreach (var table in BackupSnapshotValidator.BackupTables.Reverse())
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = $"DELETE FROM [{table}]";
                delete.ExecuteNonQuery();
            }
            foreach (var table in BackupSnapshotValidator.BackupTables)
            {
                var data = snapshot.Tables[table];
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = $"INSERT INTO [{table}] ({string.Join(",", data.Columns.Select(c => $"[{c}]"))}) " +
                    $"VALUES ({string.Join(",", data.Columns.Select((_, i) => $"@p{i}"))})";
                for (var i = 0; i < data.Columns.Count; i++) insert.Parameters.Add(new SqliteParameter($"@p{i}", DBNull.Value));
                foreach (var row in data.Rows)
                {
                    for (var i = 0; i < row.Count; i++)
                        insert.Parameters[i].Value = BackupSnapshotValidator.ToSqlValue(row[i]);
                    insert.ExecuteNonQuery();
                }
            }
            transaction.Commit();
            StartupNotice = $"数据已恢复。导入前的数据已保存在：\n{previousPath}";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Data import failed; existing data retained");
            StartupNotice = "导入失败，原有数据已保留。请在“设置 → 数据与备份”中取消待导入文件或选择有效备份。";
        }
        finally
        {
            // A consumed import is never replayed, even if cleanup fails.
            if (processingPath != null)
            {
                try { File.Delete(processingPath); }
                catch (Exception ex) { Log.Warning(ex, "Could not remove consumed import file"); }
            }
        }
    }

    private void Validate(BackupSnapshot snapshot)
    {
        using var connection = database.CreateConnection();
        var liveSchema = new Dictionary<string, IReadOnlySet<string>>();
        foreach (var table in BackupSnapshotValidator.BackupTables)
        {
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info([{table}])";
            using var reader = command.ExecuteReader();
            var columns = new HashSet<string>();
            while (reader.Read()) columns.Add(reader.GetString(1));
            liveSchema.Add(table, columns);
        }

        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "SELECT value FROM settings WHERE key='db_version'";
        var expectedDbVersion = versionCommand.ExecuteScalar() as string;
        BackupSnapshotValidator.Validate(snapshot, liveSchema, expectedDbVersion);
    }

    private static BackupSnapshot ReadSnapshot(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxImportBytes) throw new InvalidDataException("备份超过 32 MB，无法导入。");
        return JsonSerializer.Deserialize<BackupSnapshot>(stream)
            ?? throw new InvalidDataException("备份文件为空。");
    }

    private static void WriteSnapshot(string path, BackupSnapshot snapshot)
    {
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, snapshot, JsonOptions);
                if (stream.Length > MaxImportBytes)
                    throw new InvalidDataException("备份超过 32 MB，无法保存为可导入的备份文件。");
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
