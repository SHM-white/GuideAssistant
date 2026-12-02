using GuideAssistant.Services;

internal static class BookmarkTabReuseTests
{
    private sealed record Tab(string Name, string Url);

    internal static void Run()
    {
        const string video = "https://www.bilibili.com/video/BV17x411w7KC";
        var part1 = new Tab("第一P", video + "?p=1");
        var part2 = new Tab("第二P", video + "?p=2");
        var duplicate = new Tab("重复标签", part1.Url);
        var moment = new Tab("已播放过的时间点", video + "?p=1&t=30");
        var zeroMoment = new Tab("从头的时间点", video + "?t=0");
        var otherSite = new Tab("普通 URL 的 t 参数", "https://example.com/wiki?t=10");
        var tabs = new[] { part1, part2, duplicate, moment, zeroMoment, otherSite };

        void Expect(string requested, Tab? active, Tab? expected, string example)
        {
            var actual = BookmarkTabReuse.Find(tabs, active, requested, tab => tab.Url);
            if (!ReferenceEquals(actual, expected))
                throw new Exception($"Bookmark tab reuse ({example}): expected {expected}, got {actual}");
        }

        Expect(part1.Url, part2, part1, "reuse a background tab");
        Expect(part1.Url, duplicate, duplicate, "prefer active among matching duplicates");
        Expect(part2.Url, part1, part2, "respect multipart parameters");
        Expect(part2.Url + "#part", part2, null, "respect fragments");
        Expect(video, part1, null, "do not remove query parameters");
        Expect(moment.Url, moment, null, "restart a saved Bilibili moment");
        Expect(zeroMoment.Url, zeroMoment, null, "zero is still a saved moment");
        Expect(otherSite.Url, part1, otherSite, "unrelated t query parameter is not a Bilibili moment");
        Console.WriteLine("Bookmark tab reuse tests passed.");
    }
}
