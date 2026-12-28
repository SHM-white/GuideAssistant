using System.Buffers.Binary;
using System.Text.Json;
using GuideAssistant.Models;
using GuideAssistant.Services;

static void Expect(bool actual, bool expected, string description)
{
    if (actual != expected)
        throw new Exception($"{description}: expected {expected}, got {actual}");
}
var keys = new HotkeyPressTracker();
Expect(keys.OnKeyDown(0x4B), true, "first press");
Expect(keys.OnKeyDown(0x4B), false, "auto-repeat does not retrigger");
keys.OnKeyUp(0x4B);
Expect(keys.OnKeyDown(0x4B), true, "immediate second press triggers");
keys.OnKeyUp(0x4B);
Expect(keys.OnKeyDown(0x11), true, "modifier down");
Expect(keys.OnKeyDown(0x4B), true, "chord down");
Expect(keys.OnKeyDown(0x4B), false, "held chord repeat suppressed");
keys.OnKeyUp(0x11);
Expect(keys.OnKeyDown(0x4B), false, "changing modifier cannot retrigger held key");
keys.OnKeyUp(0x4B);
Expect(keys.OnKeyDown(0x4B), true, "new physical press triggers");
keys.Reset();
Expect(keys.OnKeyDown(0x4B), true, "restart clears pressed state");
Console.WriteLine("Hotkey press tracking tests passed.");

var defaults = new[]
{
    new GuideAssistant.Models.HotkeyBinding { ActionName = "play", ActionDisplay = "播放", VirtualKey = 0x4B },
    new GuideAssistant.Models.HotkeyBinding { ActionName = "pause", ActionDisplay = "暂停", VirtualKey = 0x50 },
    new GuideAssistant.Models.HotkeyBinding { ActionName = "volume", ActionDisplay = "音量", VirtualKey = 0x56 }
};
var overrides = new[]
{
    new GuideAssistant.Models.HotkeyBinding { ActionName = "play", VirtualKey = 0x50, Modifiers = 1 },
    new GuideAssistant.Models.HotkeyBinding { ActionName = "volume", VirtualKey = 0 }
};
var effective = HotkeyProfileMerger.Merge(defaults, overrides);
Expect(effective[0].VirtualKey == 0x50 && effective[0].Modifiers == 1, true,
    "game override takes precedence");
Expect(effective[1].VirtualKey == 0x50, true, "missing override inherits global");
Expect(effective[2].VirtualKey == 0, true, "explicit unbound remains disabled");
Expect(defaults[0].VirtualKey == 0x4B, true, "default bindings are never modified");
Expect(HotkeyProfileMerger.Merge(defaults, null)[0].VirtualKey == 0x4B, true,
    "switching away from game restores original key");
var duplicateOverrides = new[]
{
    new GuideAssistant.Models.HotkeyBinding { ActionName = "play", VirtualKey = 0x31 },
    new GuideAssistant.Models.HotkeyBinding { ActionName = "pause", VirtualKey = 0x31 }
};
var duplicates = HotkeyProfileMerger.Merge(defaults, duplicateOverrides);
Expect(duplicates[0].VirtualKey == duplicates[1].VirtualKey, true,
    "multiple actions may deliberately share a hotkey");
Console.WriteLine("Game-specific hotkey profile tests passed.");

static void DirectionTest(string text, bool filter, double? expectedAngle, DirectionReference? expectedReference, string description)
{
    var match = DirectionWords.TryResolve(text, filter);
    Expect(match.HasValue, expectedAngle.HasValue, description + " exists");
    if (match is { } value)
    {
        Expect(Math.Abs(value.Angle - expectedAngle!.Value) < 0.001, true, description + " angle");
        Expect(value.Reference == expectedReference, true, description + " reference");
    }
}

DirectionTest("敌人在东北方向", false, 45, DirectionReference.Compass, "compass northeast");
DirectionTest("往西边走", false, 270, DirectionReference.Compass, "compass west");
DirectionTest("小地图左上角有入口", true, 315, DirectionReference.Map, "small map corner");
DirectionTest("地图的右侧有标记", true, 90, DirectionReference.Map, "explicit map right");
DirectionTest("在地图上方", true, 0, DirectionReference.Map, "map top");
DirectionTest("去北方", true, null, null, "filter requires map mention");
DirectionTest("大地图西北方向", true, null, null, "big map suppressed by filter");
DirectionTest("大地图西北方向", false, 315, DirectionReference.Compass, "big map override");
DirectionTest("敌人在我的正前方", false, null, null, "forward is not north");
DirectionTest("小地图上敌人在我的左前方", true, null, null, "camera-relative left forward not northwest");
DirectionTest("地图在面前", false, null, null, "facing is not north");
DirectionTest("往前走，随后向右", false, null, null, "movement is not a map bearing");
DirectionTest("地图右上角", false, 45, DirectionReference.Map, "disabled filter still resolves map");
DirectionTest("地图右上角", true, 45, DirectionReference.Map, "map corner prioritized over shorter right");
DirectionTest("东西都可以", false, null, null, "single cardinal characters do not match ordinary words");
DirectionTest("北", false, 0, DirectionReference.Compass, "single explicit compass word");
DirectionTest("", false, null, null, "empty caption");
Expect(DirectionService.ParseDirection("正前方") == null, true, "overlay refuses camera-relative headings");
Expect(DirectionService.ParseDirection("地图左下角")?.angle == 225, true, "overlay uses shared map resolver");
Console.WriteLine("Direction reference and minimap filtering tests passed.");

// 16-point bearings, clock-face bearings, false-positive guard, and custom lexicon
DirectionTest("北偏东有宝箱", false, 22.5, DirectionReference.Compass, "16-point NNE");
DirectionTest("东北偏东方向", false, 67.5, DirectionReference.Compass, "16-point ENE");
DirectionTest("西偏南撤退", false, 247.5, DirectionReference.Compass, "16-point WSW");
DirectionTest("西北偏北入口", false, 337.5, DirectionReference.Compass, "16-point NNW");
DirectionTest("12点钟方向", false, 0, DirectionReference.Compass, "clock 12");
DirectionTest("3点方向注意", false, 90, DirectionReference.Compass, "clock 3");
DirectionTest("小地图9点钟方向", true, 270, DirectionReference.Map, "clock 9 map");
DirectionTest("3点吃饭", false, null, null, "ordinary time never matches");
DirectionTest("10点刷新boss", false, null, null, "refresh time never matches");
var lexicon = new[]
{
    new CustomDirectionEntry("钟楼侧", 135, "东南", DirectionReference.Compass)
};
var customHit = DirectionWords.TryResolve("去钟楼侧集合", false, lexicon);
Expect(customHit.HasValue && Math.Abs(customHit.Value.Angle - 135) < 0.001 && customHit.Value.Label == "东南", true, "custom lexicon phrase");
Console.WriteLine("Enhanced direction lexicon tests passed.");

// SubtitleSearchIndex & cross-platform timestamp URLs
var subData = new SubtitleData
{
    Page = 2,
    Items = new List<SubtitleItem>
    {
        new() { From = 10, To = 12, Content = "先看小地图" },
        new() { From = 12.5, To = 15, Content = "Boss 在东北方向出现" },
        new() { From = 15, To = 18, Content = "记得切换装备" },
    }
};
var textHits = SubtitleSearchIndex.Search(subData, "boss", 10, directionOnly: false, minimapFilter: false);
Expect(textHits.Count == 1, true, "case-insensitive English search");
Expect(textHits[0].ContextSnippet.Contains("先看小地图") && textHits[0].ContextSnippet.Contains("记得切换装备"), true, "context snippet includes neighbors");
Expect(textHits[0].Direction is { Angle: 45 }, true, "search attaches resolved direction");
var dirOnlyHits = SubtitleSearchIndex.Search(subData, "", 10, directionOnly: true, minimapFilter: true);
Expect(dirOnlyHits.Count == 0, true, "directionOnly respects minimapFilter");
var dirOnlyNoFilter = SubtitleSearchIndex.Search(subData, "", 10, directionOnly: true, minimapFilter: false);
Expect(dirOnlyNoFilter.Count == 1, true, "directionOnly without minimapFilter finds match");

Expect(SubtitleSearchIndex.BuildTimestampUrl("https://www.bilibili.com/video/BV1xx?p=2", 125.9)
    == "https://www.bilibili.com/video/BV1xx?p=2&t=125", true, "Bilibili preserves p=2");
Expect(SubtitleSearchIndex.BuildTimestampUrl("https://www.bilibili.com/video/BV1xx?p=2&t=10#reply", 42.2)
    == "https://www.bilibili.com/video/BV1xx?p=2&t=42#reply", true, "replaces existing t= and keeps fragment");
Expect(SubtitleSearchIndex.BuildTimestampUrl("https://www.youtube.com/watch?v=abc", -5)
    == "https://www.youtube.com/watch?v=abc&t=0", true, "negative clamped to 0");
Console.WriteLine("SubtitleSearchIndex and timestamp URL tests passed.");

var primaryWorkArea = new ScreenRect(0, 40, 1920, 1000);
var leftWorkArea = new ScreenRect(-1280, 0, 1280, 900);
var rightWorkArea = new ScreenRect(1920, 120, 1600, 900);
var onScreen = new ScreenRect(100, 100, 800, 600);
Expect(MonitorBoundsClamper.ClampWindowRect(onScreen, [primaryWorkArea]) == onScreen,
    true, "on-screen bounds are preserved");
Expect(MonitorBoundsClamper.ClampWindowRect(onScreen with { Top = 0 }, [primaryWorkArea])
    == (onScreen with { Top = primaryWorkArea.Top }), true, "partially visible window is moved below the top edge");
Expect(MonitorBoundsClamper.ClampWindowRect(onScreen with { Left = 2500 }, [leftWorkArea, primaryWorkArea])
    == (onScreen with { Left = primaryWorkArea.Right - onScreen.Width }), true, "disconnected monitor bounds move fully onto the nearest display");
Expect(MonitorBoundsClamper.ClampWindowRect(new ScreenRect(0, 40, 4000, 2000), [primaryWorkArea])
    == primaryWorkArea, true, "oversized window is limited to the monitor dimensions");
Expect(MonitorBoundsClamper.ClampWindowRect(new ScreenRect(2500, 30, 100, 50), [])
    == new ScreenRect(2500, 30, 320, 200), true, "empty monitor list preserves position and applies minimum size");
Expect(MonitorBoundsClamper.ClampWindowRect(new ScreenRect(1700, 60, 800, 600), [primaryWorkArea, rightWorkArea])
    == new ScreenRect(1700, 120, 800, 600), true, "overlapping window is clamped to the display with greater overlap");
Console.WriteLine("Monitor bounds clamping tests passed.");

const string bilibiliVideo = "https://www.bilibili.com/video/BV1xx411c7mD";
Expect(VideoProgressPolicy.TryBuildVideoKey(bilibiliVideo, out var defaultVideoKey) && defaultVideoKey == "BV1xx411c7mD#p1",
    true, "Bilibili video defaults to page one");
Expect(VideoProgressPolicy.TryBuildVideoKey(bilibiliVideo + "?p=3", out var pageThreeVideoKey) && pageThreeVideoKey == "BV1xx411c7mD#p3",
    true, "Bilibili progress is keyed by page");
Expect(VideoProgressPolicy.TryBuildVideoKey(bilibiliVideo + "?p=0", out var invalidPageVideoKey) && invalidPageVideoKey == "BV1xx411c7mD#p1",
    true, "invalid page falls back to page one");
Expect(VideoProgressPolicy.TryBuildVideoKey("https://bilibili.com/video/bv1xx411c7mD", out var lowercaseVideoKey) &&
    lowercaseVideoKey == "BV1xx411c7mD#p1", true, "BVID prefix is normalized and the rest of the ID is preserved");
Expect(VideoProgressPolicy.TryBuildVideoKey("https://bilibili.com.example.org/video/BV1xx411c7mD", out _),
    false, "non-Bilibili URL is rejected");
Expect(VideoProgressPolicy.ShouldAutoResume(30, 100, bilibiliVideo + "?t=45"), false, "explicit timestamp disables auto-resume");
Expect(VideoProgressPolicy.ShouldPersistProgress(4.9, 100), false, "positions before five seconds are skipped");
Expect(VideoProgressPolicy.ShouldClearCompleted(90, 100), true, "progress at the completion threshold is cleared");
Expect(VideoProgressPolicy.ShouldPersistProgress(90, 100), false, "progress at the completion threshold is skipped");
Expect(VideoProgressPolicy.ShouldPersistProgress(30, 100), true, "mid-video progress is saved");
Expect(VideoProgressPolicy.ShouldAutoResume(30, 100, bilibiliVideo), true, "mid-video progress can be resumed");
Expect(VideoProgressPolicy.ShouldPersistProgress(5, 0), true, "progress is saved at five seconds with unknown duration");
Console.WriteLine("Bilibili video progress policy tests passed.");

var nowUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
var suspendIdleAfter = TimeSpan.FromMinutes(10);
var tabSnapshots = new[]
{
    new TabActivitySnapshot("active", nowUtc.AddMinutes(-90), true, false, false),
    new TabActivitySnapshot("audio", nowUtc.AddMinutes(-60), false, true, false),
    new TabActivitySnapshot("old-a", nowUtc.AddMinutes(-30), false, false, false),
    new TabActivitySnapshot("idle", nowUtc.AddMinutes(-10), false, false, false),
    new TabActivitySnapshot("suspended", nowUtc.AddMinutes(-25), false, false, true),
    new TabActivitySnapshot("fresh", nowUtc.AddMinutes(-9), false, false, false),
    new TabActivitySnapshot("old-Z", nowUtc.AddMinutes(-30), false, false, false)
};
var lifecycle = TabLifecyclePolicy.Evaluate(tabSnapshots, nowUtc, suspendIdleAfter);
Expect(lifecycle.TabsToEvict.SequenceEqual(["old-Z", "old-a"]), true,
    "eviction targets the oldest quiet background tabs with ordinal tie-breaking");
Expect(lifecycle.TabsToSuspend.SequenceEqual(["idle"]), true,
    "the idle threshold suspends a retained tab and skips fresh and already suspended tabs");
Expect(lifecycle.TabsToSuspend.Intersect(lifecycle.TabsToEvict).Any(), false,
    "suspension and eviction decisions are disjoint");

var warmLifecycle = TabLifecyclePolicy.Evaluate(tabSnapshots, nowUtc, suspendIdleAfter, maxWarmBackgroundTabs: 6);
Expect(warmLifecycle.TabsToEvict.Count == 0 && warmLifecycle.TabsToSuspend.SequenceEqual(["old-Z", "old-a", "idle"]),
    true, "retained idle tabs are suspended oldest first");
var zeroWarmLifecycle = TabLifecyclePolicy.Evaluate(tabSnapshots, nowUtc, suspendIdleAfter, maxWarmBackgroundTabs: -1);
Expect(zeroWarmLifecycle.TabsToSuspend.Count == 0 &&
    zeroWarmLifecycle.TabsToEvict.SequenceEqual(["old-Z", "old-a", "suspended", "idle", "fresh"]), true,
    "a negative warm limit is clamped to zero and active and audio tabs remain protected");
Console.WriteLine("Tab lifecycle policy tests passed.");

Expect(SiteAdapterRegistry.TryParseVideo(bilibiliVideo + "?p=2&t=35", out var bilibiliInfo) &&
    bilibiliInfo is { Site: VideoSiteKind.Bilibili, VideoId: "BV1xx411c7mD", Page: 2,
        TimestampSeconds: 35, CanonicalKey: "bilibili:BV1xx411c7mD#p2" },
    true, "Bilibili parses the BVID, part number, and timestamp");
Expect(SiteAdapterRegistry.TryParseVideo("http://bilibili.com/video/bv1xx411c7mD?p=0", out var bilibiliDefault) &&
    bilibiliDefault is { VideoId: "BV1xx411c7mD", Page: 1, CanonicalKey: "bilibili:BV1xx411c7mD#p1" },
    true, "Bilibili normalizes the BV prefix and defaults invalid page numbers to one");

const string youtubeWatch = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
Expect(SiteAdapterRegistry.TryParseVideo(youtubeWatch + "&t=1m30s", out var youtubeWatchInfo) &&
    youtubeWatchInfo is { Site: VideoSiteKind.YouTube, VideoId: "dQw4w9WgXcQ", Page: 1,
        TimestampSeconds: 90, CanonicalKey: "youtube:dQw4w9WgXcQ" },
    true, "YouTube watch URLs parse a minute-and-second duration");
Expect(SiteAdapterRegistry.TryParseVideo("https://youtu.be/abc123?t=1h2m3s", out var youtubeShortLinkInfo) &&
    youtubeShortLinkInfo is { Site: VideoSiteKind.YouTube, VideoId: "abc123", TimestampSeconds: 3723,
        CanonicalKey: "youtube:abc123" }, true, "YouTube short links parse hours, minutes, and seconds");
Expect(SiteAdapterRegistry.TryParseVideo("https://youtube.com/shorts/xyz987", out var youtubeShortsInfo) &&
    youtubeShortsInfo is { Site: VideoSiteKind.YouTube, VideoId: "xyz987", TimestampSeconds: null,
        CanonicalKey: "youtube:xyz987" }, true, "YouTube Shorts parse without a timestamp");
foreach (var secondsText in new[] { "125", "125s" })
{
    Expect(SiteAdapterRegistry.TryParseVideo(youtubeWatch + "&t=" + secondsText, out var youtubeSecondsInfo) &&
        youtubeSecondsInfo.TimestampSeconds == 125, true, "YouTube parses seconds as " + secondsText);
}

Expect(SiteAdapterRegistry.BuildTimestampUrl(bilibiliVideo + "?p=2&t=35#reply", -5)
    == bilibiliVideo + "?p=2&t=0#reply", true, "Bilibili timestamp URLs clamp negative values and preserve the page and fragment");
Expect(SiteAdapterRegistry.BuildTimestampUrl(youtubeWatch + "&t=90&list=playlist#comments", 42.9)
    == youtubeWatch + "&t=42&list=playlist#comments", true, "YouTube timestamp URLs replace and floor the timestamp");
const string genericVideo = "https://example.org/video?quality=hd#player";
Expect(SiteAdapterRegistry.Resolve(genericVideo).Kind == VideoSiteKind.Generic &&
    !SiteAdapterRegistry.TryParseVideo(genericVideo, out _), true, "unknown HTTP sites use the generic adapter");
Expect(SiteAdapterRegistry.BuildTimestampUrl(genericVideo, double.PositiveInfinity)
    == "https://example.org/video?quality=hd&t=0#player", true, "generic timestamp URLs preserve the query and fragment");
Expect(SiteAdapterRegistry.Resolve("not a URL").Kind == VideoSiteKind.Generic &&
    !SiteAdapterRegistry.TryParseVideo("not a URL", out _) &&
    SiteAdapterRegistry.BuildTimestampUrl("not a URL", 30) == "not a URL" &&
    SiteAdapterRegistry.BuildTimestampUrl("file:///video.mp4", 30) == "file:///video.mp4" &&
    SiteAdapterRegistry.BuildTimestampUrl(null, 30) == "", true, "invalid and non-HTTP URLs fall back cleanly");
Console.WriteLine("Site adapter registry tests passed.");

using (var stream = new BlockingPcmStream())
{
    stream.Append([1, 2, 3, 4]);
    stream.Append([5, 6, 7]);
    var buffer = new byte[7];
    Expect(stream.Read(buffer, 0, 2) == 2, true, "a partial read consumes the start of the first PCM chunk");

    stream.Complete();
    Expect(stream.Read(buffer, 2, 5) == 2, true, "completion preserves the rest of the first PCM chunk");
    Expect(stream.Read(buffer, 4, 2) == 2, true, "reading continues into the next PCM chunk");
    Expect(stream.Read(buffer, 6, 1) == 1, true, "completion preserves the last buffered PCM byte");
    Expect(buffer.SequenceEqual<byte>([1, 2, 3, 4, 5, 6, 7]), true, "partial reads preserve PCM byte order");
    Expect(stream.Read(buffer, 0, buffer.Length) == 0, true, "the completed PCM stream returns EOF after draining");
}

using (var stream = new BlockingPcmStream())
{
    var bytesRead = -1;
    var reader = new Thread(() => bytesRead = stream.Read(new byte[1], 0, 1)) { IsBackground = true };
    reader.Start();
    Expect(SpinWait.SpinUntil(() => (reader.ThreadState & ThreadState.WaitSleepJoin) != 0, TimeSpan.FromSeconds(2)),
        true, "the reader blocks on an empty PCM stream");

    stream.Dispose();
    Expect(reader.Join(TimeSpan.FromSeconds(2)), true, "disposing the PCM stream releases the blocked reader");
    Expect(bytesRead == 0, true, "the released reader returns EOF");
}

using (var stream = new BlockingPcmStream(maxBufferedBytes: 4))
{
    byte[] oversizedChunk = [9, 8, 7, 6, 5];
    var append = Task.Run(() => stream.Append(oversizedChunk));
    Expect(append.Wait(TimeSpan.FromSeconds(2)), true, "an oversized PCM chunk can be appended to an empty stream");

    stream.Complete();
    var buffer = new byte[oversizedChunk.Length];
    Expect(stream.Read(buffer, 0, buffer.Length) == buffer.Length && buffer.SequenceEqual(oversizedChunk),
        true, "the entire oversized PCM chunk can be read");
}

using (var stream = new BlockingPcmStream(maxBufferedBytes: 19))
{
    var expected = new byte[1001];
    new Random(42).NextBytes(expected);
    var producer = Task.Run(() =>
    {
        const int chunkSize = 13;
        for (int offset = 0; offset < expected.Length; offset += chunkSize)
            stream.Append(expected[offset..Math.Min(offset + chunkSize, expected.Length)]);
        stream.Complete();
    });
    var consumer = Task.Run(() =>
    {
        using var received = new MemoryStream();
        stream.CopyTo(received, bufferSize: 7);
        return received.ToArray();
    });

    Expect(Task.WaitAll([producer, consumer], TimeSpan.FromSeconds(5)), true,
        "the concurrent PCM producer and consumer finish");
    Expect(consumer.Result.SequenceEqual(expected), true, "the concurrent PCM transfer preserves every byte");
}
Console.WriteLine("Blocking PCM stream tests passed.");

{
    const int frameCount = 18;
    const int stereoFrameBytes = 2 * sizeof(float);
    var input = new byte[frameCount * stereoFrameBytes];
    for (int frame = 0; frame < frameCount; frame++)
    {
        int offset = frame * stereoFrameBytes;
        BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(offset), frame / 16f);
        BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(offset + sizeof(float)), (frame - 8) / 16f);
    }

    var full = new AudioPcmResampler(48000, 2, 32, isFloat: true).Convert(input, input.Length);
    Expect(full.Length == frameCount / 3 * sizeof(short), true,
        "48 kHz stereo float becomes 16 kHz mono PCM16 at exactly 3:1");
    Expect(BinaryPrimitives.ReadInt16LittleEndian(full) == -8192, true, "stereo channels are averaged");

    const int split = 5 * stereoFrameBytes;
    var resampler = new AudioPcmResampler(48000, 2, 32, isFloat: true);
    var first = resampler.Convert(input[..split], split);
    var second = resampler.Convert(input[split..], input.Length - split);
    Expect(first.Concat(second).SequenceEqual(full), true, "resampling phase carries across an uneven callback split");
}

{
    short[] samples = [short.MinValue, -20000, -1, 0, 1, 16385, 20000, short.MaxValue];
    var input = new byte[samples.Length * sizeof(short)];
    for (int i = 0; i < samples.Length; i++)
        BinaryPrimitives.WriteInt16LittleEndian(input.AsSpan(i * sizeof(short)), samples[i]);

    var resampler = new AudioPcmResampler(16000, 1, 16, isFloat: false);
    Expect(resampler.Convert(input, input.Length).SequenceEqual(input), true, "16 kHz mono PCM16 passes through byte for byte");
}

{
    var input = new byte[2 * sizeof(float)];
    BinaryPrimitives.WriteSingleLittleEndian(input, 2.5f);
    BinaryPrimitives.WriteSingleLittleEndian(input.AsSpan(sizeof(float)), -2.5f);
    var output = new AudioPcmResampler(16000, 1, 32, isFloat: true).Convert(input, input.Length);
    Expect(BinaryPrimitives.ReadInt16LittleEndian(output) == short.MaxValue, true, "positive float samples clamp to 32767");
    Expect(BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(sizeof(short))) == short.MinValue, true,
        "negative float samples clamp to -32768");
}

foreach (var format in new[]
{
    (SampleRate: 0, Channels: 1, Bits: 16, IsFloat: false, TargetRate: 16000),
    (SampleRate: 16000, Channels: 0, Bits: 16, IsFloat: false, TargetRate: 16000),
    (SampleRate: 16000, Channels: 1, Bits: 16, IsFloat: false, TargetRate: 0),
    (SampleRate: 16000, Channels: 1, Bits: 16, IsFloat: true, TargetRate: 16000),
    (SampleRate: 16000, Channels: 1, Bits: 32, IsFloat: false, TargetRate: 16000)
})
{
    var rejected = false;
    try
    {
        _ = new AudioPcmResampler(format.SampleRate, format.Channels, format.Bits, format.IsFloat, format.TargetRate);
    }
    catch (NotSupportedException)
    {
        rejected = true;
    }
    Expect(rejected, true, $"unsupported PCM format {format} throws NotSupportedException");
}
Console.WriteLine("Audio PCM resampler tests passed.");

var backupTables = BackupSnapshotValidator.BackupTables;
var gameConfigsIndex = Array.IndexOf(backupTables, "game_configs");
var gameWorkspacesIndex = Array.IndexOf(backupTables, "game_workspaces");
Expect(backupTables.Contains("video_progress") && gameWorkspacesIndex >= 0, true,
    "backups include video progress and game workspaces");
Expect(gameConfigsIndex >= 0 && gameConfigsIndex < gameWorkspacesIndex, true,
    "restore inserts game configs before game workspaces");

var backupSchema = new Dictionary<string, IReadOnlySet<string>>
{
    ["games"] = new HashSet<string> { "id" },
    ["game_configs"] = new HashSet<string> { "id" },
    ["bookmark_folders"] = new HashSet<string> { "id" },
    ["tags"] = new HashSet<string> { "id" },
    ["bookmarks"] = new HashSet<string> { "id" },
    ["hotkey_profiles"] = new HashSet<string> { "id" },
    ["hotkey_bindings"] = new HashSet<string> { "id" },
    ["window_states"] = new HashSet<string> { "id" },
    ["settings"] = new HashSet<string> { "key", "value" },
    ["video_progress"] = new HashSet<string> { "position_seconds" },
    ["game_workspaces"] = new HashSet<string> { "config_id" }
};

BackupSnapshot CreateBackupSnapshot(string dbVersion = "6")
{
    var snapshot = new BackupSnapshot
    {
        Tables = backupSchema.ToDictionary(table => table.Key,
            table => new BackupTableData { Columns = table.Value.ToList() })
    };
    snapshot.Tables["settings"].Columns = ["value", "key"];
    snapshot.Tables["settings"].Rows.Add([
        JsonSerializer.SerializeToElement(dbVersion), JsonSerializer.SerializeToElement("db_version")]);
    snapshot.Tables["video_progress"].Rows.Add([JsonSerializer.SerializeToElement(42.5)]);
    snapshot.Tables["game_workspaces"].Rows.Add([JsonSerializer.SerializeToElement(1)]);
    return snapshot;
}

void ExpectInvalidBackup(BackupSnapshot snapshot, string description)
{
    try
    {
        BackupSnapshotValidator.Validate(snapshot, backupSchema, "6");
    }
    catch (InvalidDataException)
    {
        return;
    }

    throw new Exception($"{description}: expected InvalidDataException");
}

BackupSnapshotValidator.Validate(CreateBackupSnapshot(), backupSchema, "6");

foreach (var table in new[] { "video_progress", "game_workspaces" })
{
    var incompleteBackup = CreateBackupSnapshot();
    incompleteBackup.Tables.Remove(table);
    ExpectInvalidBackup(incompleteBackup, $"backup is missing {table}");
}

var v5Backup = CreateBackupSnapshot("5");
v5Backup.Tables.Remove("video_progress");
v5Backup.Tables.Remove("game_workspaces");
ExpectInvalidBackup(v5Backup, "v5 backup is missing both v6 tables");
ExpectInvalidBackup(CreateBackupSnapshot("5"), "backup database version is 5 but live database version is 6");

var duplicateColumnBackup = CreateBackupSnapshot();
duplicateColumnBackup.Tables["settings"].Columns = ["key", "key"];
ExpectInvalidBackup(duplicateColumnBackup, "backup has a duplicate column name");

var wrongWidthBackup = CreateBackupSnapshot();
wrongWidthBackup.Tables["video_progress"].Rows[0].Clear();
ExpectInvalidBackup(wrongWidthBackup, "backup row has the wrong number of cells");

foreach (var nonScalarJson in new[] { "{}", "[]" })
{
    using var document = JsonDocument.Parse(nonScalarJson);
    var nonScalarBackup = CreateBackupSnapshot();
    nonScalarBackup.Tables["video_progress"].Rows[0][0] = document.RootElement;
    ExpectInvalidBackup(nonScalarBackup, $"backup contains a {document.RootElement.ValueKind} cell");
}

Console.WriteLine("Backup snapshot validation tests passed.");

Expect(BookmarkAuditService.NormalizeBookmarkKey("  " + bilibiliVideo + "?p=3&t=125.9#reply  ")
    == "bilibili:BV1xx411c7mD#p3@t=125", true, "Bilibili bookmark key includes the page and floored timestamp");
Expect(BookmarkAuditService.NormalizeBookmarkKey(bilibiliVideo + "?t=0")
    == "bilibili:BV1xx411c7mD#p1", true, "zero timestamp uses the base Bilibili bookmark key");
const string youtubeShortBookmark = "https://youtu.be/dQw4w9WgXcQ?t=1m30s";
const string youtubeBookmarkKey = "youtube:dQw4w9WgXcQ@t=90";
Expect(BookmarkAuditService.NormalizeBookmarkKey(youtubeWatch + "&t=1m30s") == youtubeBookmarkKey &&
    BookmarkAuditService.NormalizeBookmarkKey(youtubeShortBookmark) == youtubeBookmarkKey,
    true, "YouTube watch and short URLs normalize duration timestamps to the same key");
Expect(BookmarkAuditService.NormalizeBookmarkKey("HTTPS://Example.ORG:443/Guide/?Quality=HD#Player")
    == "https://example.org/Guide?Quality=HD", true, "generic bookmark key drops default port, trailing slash, and fragment");
Expect(BookmarkAuditService.NormalizeBookmarkKey("HTTP://Example.ORG:80/") == "http://example.org/" &&
    BookmarkAuditService.NormalizeBookmarkKey("http://example.org:8080/") == "http://example.org:8080/",
    true, "generic bookmark keys keep the root path and non-default ports");
Expect(BookmarkAuditService.NormalizeBookmarkKey("  Not A URL  ") == "not a url" &&
    BookmarkAuditService.NormalizeBookmarkKey(null) == "", true, "invalid bookmark keys use trimmed lowercase text");

var auditReport = BookmarkAuditService.Audit(new Bookmark[]
{
    new() { Id = 1, Url = youtubeShortBookmark, Title = "Guide", GameId = 1 },
    new() { Id = 2, Url = "file:///video.mp4", Title = "Local file", FolderId = 1 },
    new() { Id = 3, Url = "https://example.org/untitled", Title = " ", FolderId = 1 },
    new() { Id = 4, Url = "https://example.org/uncategorized", Title = "Unfiled guide" },
    new() { Id = 5, Url = youtubeWatch + "&t=90", Title = "Duplicate guide", FolderId = 1 },
    new() { Id = 6, Url = "https://example.org/invalid?t=later", Title = "Invalid timestamp", FolderId = 1 },
    new() { Id = 7, Url = youtubeWatch + "&t=-5", Title = "Negative timestamp", FolderId = 1 },
    new() { Id = 8, Url = "https://example.org/overflow?t=1e999", Title = "Infinite timestamp", FolderId = 1 },
    new() { Id = 9, Url = "https://example.org/start?t=", Title = "Empty timestamp", FolderId = 1 },
    new() { Id = 10, Url = "https://youtu.be/abc123?t=1m&t=invalid", Title = "Repeated timestamp", FolderId = 1 },
    null!,
});
Expect(auditReport.TotalCount == 10 && auditReport.HealthyCount == 2,
    true, "audit counts non-null bookmarks and accepts valid durations and empty timestamps");
Expect(auditReport.Issues.Select(issue => (issue.BookmarkId, issue.Kind, issue.NormalizedKey)).SequenceEqual(
    new (int, BookmarkIssueKind, string?)[]
    {
        (2, BookmarkIssueKind.InvalidUrl, null),
        (3, BookmarkIssueKind.EmptyTitle, null),
        (4, BookmarkIssueKind.Uncategorized, null),
        (5, BookmarkIssueKind.DuplicateUrl, youtubeBookmarkKey),
        (6, BookmarkIssueKind.InvalidTimestamp, null),
        (7, BookmarkIssueKind.InvalidTimestamp, null),
        (8, BookmarkIssueKind.InvalidTimestamp, null),
        (10, BookmarkIssueKind.InvalidTimestamp, null),
    }), true, "audit reports each issue and attaches the normalized key to the duplicate");
Expect(BookmarkAuditService.Audit(null) is { TotalCount: 0, HealthyCount: 0, Issues.Count: 0 },
    true, "null bookmark input returns an empty report");

Expect(SubtitleSearchIndex.BuildTimestampUrl(bilibiliVideo + "?p=3&t=10#reply", 42.9)
    == bilibiliVideo + "?p=3&t=42#reply", true, "subtitle timestamp URL preserves the Bilibili page and fragment");
Expect(SubtitleSearchIndex.BuildTimestampUrl(youtubeShortBookmark, 42.9)
    == "https://youtu.be/dQw4w9WgXcQ?t=42", true, "subtitle timestamp URL replaces the YouTube duration");
Expect(SubtitleSearchIndex.BuildTimestampUrl("https://example.org/video?quality=hd&t=10&t=20#player", 42.9)
    == "https://example.org/video?quality=hd&t=42#player", true, "subtitle timestamp URL replaces generic timestamps and keeps the fragment");
Expect(SubtitleSearchIndex.BuildTimestampUrl("/video?t=10", 42) == "/video?t=10" &&
    SubtitleSearchIndex.BuildTimestampUrl("file:///video.mp4", 42) == "file:///video.mp4" &&
    SubtitleSearchIndex.BuildTimestampUrl("  ", 42) == "  ", true, "relative, non-HTTP, and blank input is preserved");
Console.WriteLine("Bookmark audit and timestamp delegation tests passed.");
