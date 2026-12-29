using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GuideAssistant.Models;

namespace GuideAssistant.Services;

public enum HotkeyAdvisorySeverity { Info, Warning, Critical }

public sealed record HotkeyAdvisory(
    HotkeyAdvisorySeverity Severity, string Code, string Chord, string Message, IReadOnlyList<string> Actions);

public sealed record HotkeyAuditReport(
    int BindingCount, int DuplicateChordCount, int OsReservedCount, int ShadowingCount,
    IReadOnlyList<HotkeyAdvisory> Advisories);

public static class HotkeyConflictAnalyzer
{
    private static readonly string[] ModifierOrder = ["Ctrl", "Alt", "Shift", "Win"];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<HotkeyAdvisorySeverity>() }
    };

    public static string NormalizeChord(string? chord)
    {
        if (string.IsNullOrWhiteSpace(chord))
            return string.Empty;

        var modifiers = new HashSet<string>(StringComparer.Ordinal);
        string? key = null;
        foreach (var part in chord.Split('+', StringSplitOptions.TrimEntries))
        {
            var token = part.ToUpperInvariant();
            var modifier = token switch
            {
                "CTRL" or "CONTROL" => "Ctrl",
                "ALT" => "Alt",
                "SHIFT" => "Shift",
                "WIN" or "WINDOWS" => "Win",
                _ => null
            };

            if (modifier is not null)
            {
                modifiers.Add(modifier);
                continue;
            }

            if (key is not null || token.Length == 0)
                return string.Empty;

            key = token switch
            {
                "DEL" or "DELETE" => "Del",
                "TAB" => "Tab",
                _ => token
            };
        }

        return key is null ? string.Empty : string.Join("+", ModifierOrder.Where(modifiers.Contains).Append(key));
    }

    public static HotkeyAuditReport Analyze(HotkeyProfile profile)
    {
        var chords = profile.Bindings.ToLookup(
            binding => NormalizeChord(binding.DisplayText), binding => binding.ActionName, StringComparer.Ordinal);
        var advisories = new List<HotkeyAdvisory>();
        var duplicateChordCount = 0;
        var osReservedCount = 0;
        var shadowingCount = 0;

        foreach (var group in chords)
        {
            var chord = group.Key;
            if (chord.Length == 0)
            {
                foreach (var action in group)
                {
                    advisories.Add(new(HotkeyAdvisorySeverity.Warning, "EMPTY_BINDING", chord,
                        "The binding has no usable chord.", [action]));
                }
                continue;
            }

            var actions = group.ToArray();
            HotkeyAdvisorySeverity? reservedSeverity = chord switch
            {
                "Ctrl+Alt+Del" or "Win+L" => HotkeyAdvisorySeverity.Critical,
                "Alt+F4" or "Alt+Tab" or "Win+D" or "Win+R" => HotkeyAdvisorySeverity.Warning,
                _ => null
            };
            if (reservedSeverity is { } severity)
            {
                osReservedCount++;
                advisories.Add(new(severity, "OS_RESERVED", chord,
                    "Windows reserves this shortcut.", actions));
            }

            if (actions.Length > 1)
            {
                duplicateChordCount++;
                advisories.Add(new(HotkeyAdvisorySeverity.Info, "DUPLICATE_CHORD", chord,
                    "Multiple actions share this chord. This configuration is allowed.", actions));
            }

            var separator = chord.LastIndexOf('+');
            if (separator >= 0)
            {
                var baseKey = chord[(separator + 1)..];
                if (chords.Contains(baseKey))
                {
                    shadowingCount++;
                    advisories.Add(new(HotkeyAdvisorySeverity.Warning, "MODIFIER_SHADOWING", chord,
                        $"The single-key binding for {baseKey} may also trigger in games when this chord is pressed.",
                        chords[baseKey].Concat(actions).ToArray()));
                }
            }
        }

        return new(profile.Bindings.Count, duplicateChordCount, osReservedCount, shadowingCount, advisories);
    }

    public static string FormatMarkdown(HotkeyAuditReport report)
    {
        var markdown = new StringBuilder()
            .AppendLine("# Hotkey Audit")
            .AppendLine()
            .AppendLine($"- **Bindings** {report.BindingCount}")
            .AppendLine($"- **Duplicate chords** {report.DuplicateChordCount}")
            .AppendLine($"- **OS-reserved chords** {report.OsReservedCount}")
            .AppendLine($"- **Modifier shadowing** {report.ShadowingCount}")
            .AppendLine()
            .AppendLine("## Advisories")
            .AppendLine();

        if (report.Advisories.Count == 0)
            markdown.AppendLine("No advisories.");

        foreach (var advisory in report.Advisories)
        {
            var chord = advisory.Chord.Length == 0 ? "(empty)" : $"`{advisory.Chord}`";
            markdown.AppendLine($"- **{advisory.Severity}** `{advisory.Code}` {chord}. {advisory.Message}")
                .AppendLine($"  - **Actions** {string.Join(", ", advisory.Actions)}");
        }

        return markdown.ToString();
    }

    public static string ToJson(HotkeyAuditReport report) => JsonSerializer.Serialize(report, JsonOptions);
}
