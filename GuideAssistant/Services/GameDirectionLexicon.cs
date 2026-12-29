using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GuideAssistant.Services;

public sealed record GameLexiconProfile(
    string GameId, string DisplayName, IReadOnlyList<string> Aliases, IReadOnlyList<CustomDirectionEntry> Entries);

public static class GameDirectionLexicon
{
    private static readonly IReadOnlyList<GameLexiconProfile> BuiltInProfiles = Array.AsReadOnly(new[]
    {
        CreateProfile("genshin", "原神", new[] { "genshin", "genshin impact" },
            new("七天神像上方", 0, "↑", DirectionReference.Map),
            new("锚点右侧", 90, "→", DirectionReference.Map),
            new("秘境入口北侧", 0, "北", DirectionReference.Compass)),
        CreateProfile("elden_ring", "艾尔登法环", new[] { "elden ring", "法环" },
            new("赐福北侧", 0, "北", DirectionReference.Compass),
            new("断崖西侧", 270, "西", DirectionReference.Compass),
            new("升降梯下方", 180, "↓", DirectionReference.Map)),
        CreateProfile("black_myth", "黑神话：悟空", new[] { "black myth", "wukong", "黑神话" },
            new("土地庙左侧", 270, "←", DirectionReference.Map),
            new("山门东侧", 90, "东", DirectionReference.Compass),
            new("石桥上方", 0, "↑", DirectionReference.Map)),
        CreateProfile("fps_clock", "通用钟点报点", new[] { "cs2", "valorant", "fps", "apex" },
            new("正北十二点", 0, "北", DirectionReference.Compass),
            new("正东三点", 90, "东", DirectionReference.Compass),
            new("正南六点", 180, "南", DirectionReference.Compass),
            new("正西九点", 270, "西", DirectionReference.Compass)),
        CreateProfile("minecraft", "我的世界", new[] { "minecraft", "mc" },
            new("X正方向(东)", 90, "东", DirectionReference.Compass),
            new("X负方向(西)", 270, "西", DirectionReference.Compass),
            new("Z正方向(南)", 180, "南", DirectionReference.Compass),
            new("Z负方向(北)", 0, "北", DirectionReference.Compass),
            new("X正方向", 90, "东", DirectionReference.Compass),
            new("X负方向", 270, "西", DirectionReference.Compass),
            new("Z正方向", 180, "南", DirectionReference.Compass),
            new("Z负方向", 0, "北", DirectionReference.Compass),
            new("X+", 90, "东", DirectionReference.Compass),
            new("X-", 270, "西", DirectionReference.Compass),
            new("Z+", 180, "南", DirectionReference.Compass),
            new("Z-", 0, "北", DirectionReference.Compass),
            new("+X", 90, "东", DirectionReference.Compass),
            new("-X", 270, "西", DirectionReference.Compass),
            new("+Z", 180, "南", DirectionReference.Compass),
            new("-Z", 0, "北", DirectionReference.Compass))
    });

    private static readonly JsonSerializerOptions ProfileJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private static GameLexiconProfile CreateProfile(
        string id, string name, string[] aliases, params CustomDirectionEntry[] entries) =>
        new(id, name, Array.AsReadOnly(aliases), Array.AsReadOnly(entries));

    public static IReadOnlyList<GameLexiconProfile> GetBuiltInProfiles() => BuiltInProfiles;

    public static GameLexiconProfile? FindProfile(
        string? gameNameOrId, IEnumerable<GameLexiconProfile>? extraProfiles = null)
    {
        if (string.IsNullOrWhiteSpace(gameNameOrId)) return null;

        var name = gameNameOrId.Trim();
        bool Matches(string candidate) => string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase);
        bool MatchesProfile(GameLexiconProfile profile) =>
            Matches(profile.GameId) || Matches(profile.DisplayName) || profile.Aliases.Any(Matches);

        return extraProfiles?.FirstOrDefault(MatchesProfile) ?? BuiltInProfiles.FirstOrDefault(MatchesProfile);
    }

    public static IReadOnlyList<CustomDirectionEntry> MergeEntries(params IReadOnlyList<CustomDirectionEntry>?[] sources)
    {
        var merged = new Dictionary<string, CustomDirectionEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            if (source is null) continue;
            foreach (var entry in source)
            {
                var phrase = entry.Phrase.Trim();
                if (phrase.Length > 0)
                    merged[phrase] = entry with { Phrase = phrase };
            }
        }

        return merged.Values.ToArray();
    }

    public static DirectionMatch? ResolveWithProfile(
        string? fullText, string? gameNameOrId, bool requireMinimapMention = false,
        IReadOnlyList<CustomDirectionEntry>? userOverrides = null,
        IEnumerable<GameLexiconProfile>? extraProfiles = null)
    {
        var profile = FindProfile(gameNameOrId, extraProfiles);
        return DirectionWords.TryResolve(fullText, requireMinimapMention, MergeEntries(profile?.Entries, userOverrides));
    }

    public static string SerializeProfiles(IReadOnlyList<GameLexiconProfile> profiles) =>
        JsonSerializer.Serialize(profiles, ProfileJsonOptions);

    public static IReadOnlyList<GameLexiconProfile> DeserializeProfiles(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<GameLexiconProfile>();

        try
        {
            var profiles = JsonSerializer.Deserialize<GameLexiconProfile[]>(json, ProfileJsonOptions)
                ?? Array.Empty<GameLexiconProfile>();
            if (profiles.Any(profile => profile is null || profile.GameId is null || profile.DisplayName is null ||
                profile.Aliases is null || profile.Entries is null ||
                profile.Entries.Any(entry => entry is null || entry.Phrase is null || entry.Label is null)))
                throw new FormatException("Game direction profiles are missing required fields.");

            return profiles;
        }
        catch (JsonException exception)
        {
            throw new FormatException("Invalid game direction profile JSON.", exception);
        }
    }
}
