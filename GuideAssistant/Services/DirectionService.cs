namespace GuideAssistant.Services;

/// <summary>Convert a complete subtitle into a compass/map arrow heading.</summary>
public sealed class DirectionService
{
    // Keep the Settings selection visible to existing static callers.
    private static volatile string? _activeLexiconProfileId;

    public string? ActiveLexiconProfileId
    {
        get => _activeLexiconProfileId;
        set => _activeLexiconProfileId = value;
    }

    public static (double angle, string label)? ParseDirection(string text)
    {
        var profileId = _activeLexiconProfileId;
        var match = !string.IsNullOrWhiteSpace(profileId) && GameDirectionLexicon.FindProfile(profileId) is not null
            ? GameDirectionLexicon.ResolveWithProfile(text, profileId)
            : DirectionWords.TryResolve(text);
        return match is { } direction ? (direction.Angle, direction.Label) : null;
    }
}
