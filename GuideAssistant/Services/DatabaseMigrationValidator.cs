using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GuideAssistant.Services;

public sealed record SchemaMismatch(string Table, string Kind, string Detail);

public sealed record MigrationValidationReport(int TargetVersion, bool Ok, IReadOnlyList<SchemaMismatch> Mismatches);

public static class DatabaseMigrationValidator
{
    public const int CurrentSchemaVersion = 6;

    // Initialization provides the v1 baseline. Database.cs has no separate v2 migration.
    private static readonly (int Version, string Description)[] MigrationSteps =
    [
        (1, "v1 creates the base tables and seeds default window states."),
        (3, "v3 backs up existing bookmarks when needed and adds bookmarks.folder_id."),
        (4, "v4 adds hotkey_profiles.game_config_id and its partial unique index."),
        (5, "v5 backs up the database and adds, backfills, and indexes bookmarks.game_config_id."),
        (6, "v6 creates the video_progress and game_workspaces tables.")
    ];

    public static IReadOnlyDictionary<string, IReadOnlySet<string>> GetExpectedV6Schema() =>
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["games"] = Columns("id", "name", "icon_path", "created_at"),
            ["game_configs"] = Columns("id", "game_name", "game_path", "helper_path", "launch_args", "auto_detect", "created_at"),
            ["bookmark_folders"] = Columns("id", "name", "sort_order", "created_at"),
            ["tags"] = Columns("id", "name"),
            ["bookmarks"] = Columns("id", "game_id", "title", "url", "favicon_url", "tags", "notes", "is_favorite",
                "created_at", "updated_at", "folder_id", "game_config_id"),
            ["hotkey_profiles"] = Columns("id", "name", "game_id", "game_config_id", "is_default"),
            ["hotkey_bindings"] = Columns("id", "profile_id", "action_name", "action_display", "modifiers", "virtual_key",
                "display_text"),
            ["window_states"] = Columns("id", "window_name", "x", "y", "width", "height", "opacity", "is_always_on_top"),
            ["settings"] = Columns("key", "value"),
            ["video_progress"] = Columns("video_key", "url", "title", "position_seconds", "duration_seconds", "updated_at"),
            ["game_workspaces"] = Columns("game_config_id", "main_x", "main_y", "main_width", "main_height", "opacity",
                "toolbar_x", "toolbar_y", "toolbar_width", "toolbar_height", "last_url", "updated_at")
        };

    private static IReadOnlySet<string> Columns(params string[] names) => new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);

    public static MigrationValidationReport ValidateSchema(
        IReadOnlyDictionary<string, IReadOnlySet<string>> actualSchema, int? actualVersion = null)
    {
        var expectedSchema = GetExpectedV6Schema();
        var missingTables = expectedSchema.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mismatches = new List<SchemaMismatch>();

        foreach (var (table, columns) in actualSchema)
        {
            if (!expectedSchema.TryGetValue(table, out var expectedColumns))
            {
                mismatches.Add(new(table, "UnexpectedTable", "Table is outside the v6 schema."));
                continue;
            }

            missingTables.Remove(table);
            foreach (var column in expectedColumns.Except(columns, StringComparer.OrdinalIgnoreCase))
                mismatches.Add(new(table, "MissingColumn", column));
            foreach (var column in columns.Except(expectedColumns, StringComparer.OrdinalIgnoreCase))
                mismatches.Add(new(table, "UnexpectedColumn", column));
        }

        foreach (var table in missingTables)
            mismatches.Add(new(table, "MissingTable", "Required v6 table is missing."));

        if (actualVersion.HasValue && actualVersion.Value != CurrentSchemaVersion)
            mismatches.Add(new("settings", "VersionMismatch",
                $"Expected db_version {CurrentSchemaVersion}, found {actualVersion.Value}."));

        return new(CurrentSchemaVersion, mismatches.Count == 0, mismatches.AsReadOnly());
    }

    public static IReadOnlyList<string> PlanMissingMigrationSteps(int fromVersion, int toVersion = CurrentSchemaVersion)
    {
        if (fromVersion < 0)
            throw new ArgumentOutOfRangeException(nameof(fromVersion));
        if (toVersion < fromVersion)
            throw new ArgumentOutOfRangeException(nameof(toVersion));

        return MigrationSteps.Where(step => step.Version > fromVersion && step.Version <= toVersion)
            .Select(step => step.Description).ToArray();
    }

    public static void CrossCheckBackupCompatibility(BackupSnapshot snapshot,
        IReadOnlyDictionary<string, IReadOnlySet<string>> actualSchema)
    {
        var report = ValidateSchema(actualSchema);
        if (!report.Ok)
        {
            var details = string.Join(", ", report.Mismatches.Select(mismatch =>
                $"{mismatch.Table} {mismatch.Kind} ({mismatch.Detail})"));
            throw new InvalidDataException($"Database schema does not match v{CurrentSchemaVersion}. {details}");
        }

        BackupSnapshotValidator.Validate(snapshot, actualSchema, CurrentSchemaVersion.ToString());
    }
}
