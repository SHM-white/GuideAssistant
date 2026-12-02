using GuideAssistant.Models;
using GuideAssistant.Services;

internal static class GameGuideScopeTests
{
    internal static void Run()
    {
        var a = new GameConfig { Id = 1, GameName = "A" };
        var b = new GameConfig { Id = 2, GameName = "B" };
        var renamed = new GameConfig { Id = 1, GameName = "A-revised" };
        var both = new Dictionary<int, GameConfig> { [a.Id] = a, [b.Id] = b };
        var onlyB = new Dictionary<int, GameConfig> { [b.Id] = b };
        Require(GameGuideScope.Resolve(a, null, both) == a, "foreground game starts the guide session");
        Require(GameGuideScope.Resolve(null, a, both) == a, "Alt+Tab keeps a running game");
        Require(GameGuideScope.Resolve(b, a, both) == b, "another foreground game becomes the guide scope");
        Require(GameGuideScope.Resolve(null, a, onlyB) is null, "an exited or ignored game no longer scopes the view");
        Require(GameGuideScope.Resolve(null, null, onlyB) is null, "a background game alone does not take over");
        Require(GameGuideScope.Resolve(null, a, new Dictionary<int, GameConfig> { [1] = renamed }) == renamed,
            "retained scope follows current configuration without requiring focus");

        List<Bookmark> bookmarks = [
            new() { Id = 1, GameConfigId = a.Id },
            new() { Id = 2, GameConfigId = b.Id },
            new() { Id = 3 },
            new() { Id = 4, GameId = a.Id },
            new() { Id = 5, GameConfigId = a.Id },
        ];
        Require(GameGuideScope.Filter(bookmarks, a.Id).Select(x => x.Id).SequenceEqual(new[] { 1, 5 }),
            "search results keep order and exclude general, legacy and unrelated games");
        Require(GameGuideScope.Filter(bookmarks, null).Count == 5, "no scope leaves all search results visible");
        Require(GameGuideScope.Filter(bookmarks, 99).Count == 0, "a game without matches does not leak other guides");
        Console.WriteLine("Game guide scope tests passed.");
    }

    private static void Require(bool result, string message)
    {
        if (!result) throw new Exception(message);
    }
}
