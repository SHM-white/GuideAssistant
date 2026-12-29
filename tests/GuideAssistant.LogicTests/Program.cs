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

static void TestVideoChapterService()
{
    var description = """
        01:02:03 — Final Boss
        [00:15] - Intro
        (00:45)–Gear
        00：15：Intro
        01：05 Route
        02:00:Camp
        00:60 Invalid seconds
        01:60:00 Invalid minutes
        -00:10 Invalid sign
        [00:25) Invalid brackets
        00:12:34
        Visit the guide at 00:30
        """;
    var chapters = VideoChapterService.ParseDescriptionChapters(description, 3800);
    Expect(chapters.Select(chapter => (chapter.Title, chapter.StartSeconds, chapter.EndSeconds)).SequenceEqual(
        new (string, double, double?)[]
        {
            ("Intro", 15, 45),
            ("Gear", 45, 65),
            ("Route", 65, 120),
            ("Camp", 120, 3723),
            ("Final Boss", 3723, 3800)
        }), true, "description chapters support both timestamp forms, sort, deduplicate, and set ends");
    Expect(chapters.Select(chapter => chapter.Index).SequenceEqual(Enumerable.Range(0, 5)) &&
        chapters.All(chapter => chapter.Source == VideoChapterSource.Description),
        true, "description chapters have consecutive indices and the description source");
    Expect(VideoChapterService.ParseDescriptionChapters("65:00 Late", 3900).Single()
        is { StartSeconds: 3900, EndSeconds: null }, true, "minute timestamps allow at least 60 minutes");
    Expect(VideoChapterService.ParseDescriptionChapters("00:05 Intro").Single().EndSeconds is null,
        true, "description chapter stays open without a duration");
    Expect(VideoChapterService.ParseDescriptionChapters("00:10 A\n00:10 B").Count == 2,
        true, "description chapters with the same start and different titles are kept");

    var viewPoints = VideoChapterService.ParseBilibiliViewPointsJson("""
        {"data":{"view_points":[
            {"from":20.5,"to":35,"content":"Route"},
            {"from":2,"to":12,"content":"Intro"},
            {"from":-1,"to":2,"content":"Negative start"},
            {"from":2,"to":-1,"content":"Negative end"},
            {"from":1e999,"to":12,"content":"Non-finite start"},
            {"from":2,"to":1e999,"content":"Non-finite end"},
            {"from":"bad","to":12,"content":"Wrong type"}
        ]}}
        """);
    Expect(viewPoints.SequenceEqual(new[]
    {
        new VideoChapter(0, "Intro", 2, 12, VideoChapterSource.ApiViewPoints),
        new VideoChapter(1, "Route", 20.5, 35, VideoChapterSource.ApiViewPoints)
    }), true, "Bilibili view points sort by start and skip invalid times");
    Expect(VideoChapterService.ParseBilibiliViewPointsJson(
        """{"view_points":[{"from":0,"to":1,"content":"Intro"}]}""").Count == 1,
        true, "Bilibili view points also accept a root array property");

    var pages = VideoChapterService.ParseBilibiliPagesJson("""
        {"pages":[{"page":2,"part":"Boss","duration":30.5},{"page":1,"part":"Intro","duration":60}]}
        """);
    Expect(pages.SequenceEqual(new[]
    {
        new VideoChapter(0, "Intro", 0, 60, VideoChapterSource.ApiPages),
        new VideoChapter(1, "Boss", 60, 90.5, VideoChapterSource.ApiPages)
    }), true, "Bilibili pages use cumulative durations in page order");
    Expect(VideoChapterService.ParseBilibiliPagesJson(
        """{"data":{"pages":[{"page":1,"part":"Intro","duration":60}]}}""").Count == 1,
        true, "Bilibili pages also accept a data wrapper");
    Expect(VideoChapterService.ParseBilibiliViewPointsJson("{").Count == 0 &&
        VideoChapterService.ParseBilibiliPagesJson("{").Count == 0 &&
        VideoChapterService.ParseBilibiliViewPointsJson("""{"data":{"view_points":false}}""").Count == 0 &&
        VideoChapterService.ParseBilibiliPagesJson("[]").Count == 0,
        true, "invalid Bilibili JSON returns empty chapters");

    var subtitles = new SubtitleData
    {
        Items =
        [
            new() { From = 3, To = 4, Content = "  Intro  " },
            new() { From = 5, To = 7, Content = "Keep going" },
            new() { From = 15, To = 18, Content = "  " + new string('a', 40) + "  " },
            new() { From = 27, To = 30, Content = "Finish" }
        ]
    };
    var subtitleChapters = VideoChapterService.BuildFromSubtitleGaps(subtitles);
    Expect(subtitleChapters.SequenceEqual(new[]
    {
        new VideoChapter(0, "Intro", 3, 7, VideoChapterSource.SubtitleSegments),
        new VideoChapter(1, new string('a', 31) + "…", 15, 18, VideoChapterSource.SubtitleSegments),
        new VideoChapter(2, "Finish", 27, 30, VideoChapterSource.SubtitleSegments)
    }), true, "subtitle gaps split at the threshold and titles use the trimmed first line");
    var capped = VideoChapterService.BuildFromSubtitleGaps(subtitles, maxChapters: 2);
    Expect(capped.Count == 2 && capped[1] is { StartSeconds: 15, EndSeconds: 30 },
        true, "the final capped chapter includes the remaining subtitles");
    Expect(VideoChapterService.BuildFromSubtitleGaps(subtitles, maxChapters: 0).Count == 0 &&
        VideoChapterService.BuildFromSubtitleGaps(null).Count == 0 &&
        VideoChapterService.BuildFromSubtitleGaps(new SubtitleData()).Count == 0,
        true, "missing subtitles and nonpositive chapter limits return no chapters");

    Expect(VideoChapterService.FindActiveChapter(chapters, 14) is null &&
        VideoChapterService.FindActiveChapter(chapters, 45) == chapters[1] &&
        VideoChapterService.FindActiveChapter(chapters, 3900) == chapters[^1] &&
        VideoChapterService.FindActiveChapter(viewPoints, 15) == viewPoints[0] &&
        VideoChapterService.FindActiveChapter(Array.Empty<VideoChapter>(), 0) is null,
        true, "active chapter handles start boundaries, gaps, and the end of the last chapter");
    Expect(VideoChapterService.GetNextChapter(chapters, 0) == chapters[0] &&
        VideoChapterService.GetNextChapter(chapters, 45) == chapters[2] &&
        VideoChapterService.GetNextChapter(chapters, 3723) is null,
        true, "next chapter uses a strictly later start");
    Expect(VideoChapterService.GetPreviousChapter(chapters, 0) is null &&
        VideoChapterService.GetPreviousChapter(chapters, 44) is null &&
        VideoChapterService.GetPreviousChapter(chapters, 50) == chapters[0],
        true, "previous chapter navigates to the start preceding the active chapter");
    Expect(VideoChapterService.SearchChapters(chapters, "bOsS").Single() == chapters[^1] &&
        VideoChapterService.SearchChapters(chapters, "  ").SequenceEqual(chapters),
        true, "chapter search is case-insensitive and blank search returns all chapters");
    Expect(VideoChapterService.FormatTimestamp(59.9) == "00:59" &&
        VideoChapterService.FormatTimestamp(3599.99) == "59:59" &&
        VideoChapterService.FormatTimestamp(3723.9) == "1:02:03" &&
        VideoChapterService.FormatTimestamp(-1) == "00:00" &&
        VideoChapterService.FormatTimestamp(double.NaN) == "00:00" &&
        VideoChapterService.FormatTimestamp(double.PositiveInfinity) == "00:00",
        true, "chapter timestamps floor seconds and handle invalid input");
    const string videoUrl = "https://www.bilibili.com/video/BV1xx411c7mD?p=2&t=1#reply";
    Expect(VideoChapterService.BuildChapterJumpUrl(videoUrl, viewPoints[1]) ==
        SiteAdapterRegistry.BuildTimestampUrl(videoUrl, viewPoints[1].StartSeconds),
        true, "chapter jump URL delegates to the site timestamp adapter");
}

static void TestGameDirectionLexicon()
{
    var profiles = GameDirectionLexicon.GetBuiltInProfiles();
    var expectedProfiles = new[]
    {
        (Id: "genshin", Name: "原神", Aliases: new[] { "genshin", "genshin impact" }, Phrase: "七天神像上方"),
        (Id: "elden_ring", Name: "艾尔登法环", Aliases: new[] { "elden ring", "法环" }, Phrase: "赐福北侧"),
        (Id: "black_myth", Name: "黑神话：悟空", Aliases: new[] { "black myth", "wukong", "黑神话" }, Phrase: "土地庙左侧"),
        (Id: "fps_clock", Name: "通用钟点报点", Aliases: new[] { "cs2", "valorant", "fps", "apex" }, Phrase: "正北十二点"),
        (Id: "minecraft", Name: "我的世界", Aliases: new[] { "minecraft", "mc" }, Phrase: "X正方向(东)")
    };
    Expect(profiles.Count == expectedProfiles.Length, true, "all five built-in profiles are present");
    foreach (var (id, name, aliases, phrase) in expectedProfiles)
    {
        var profile = profiles.Single(candidate => candidate.GameId == id);
        Expect(profile.DisplayName == name && profile.Aliases.SequenceEqual(aliases) &&
            profile.Entries.Any(entry => entry.Phrase == phrase), true, $"{id} preset contents");
        Expect(GameDirectionLexicon.FindProfile(id.ToUpperInvariant()) == profile &&
            GameDirectionLexicon.FindProfile(name) == profile &&
            aliases.All(alias => GameDirectionLexicon.FindProfile(" " + alias.ToUpperInvariant() + " ") == profile),
            true, $"{id} resolves by ID, name, and aliases");
    }
    Expect(GameDirectionLexicon.FindProfile("unknown") is null, true, "unknown game has no profile");

    var original = new CustomDirectionEntry(" x+ ", 90, "East", DirectionReference.Compass);
    var replacement = new CustomDirectionEntry(" X+ ", 45, "Northeast", DirectionReference.Map);
    var other = new CustomDirectionEntry("Z-", 0, "North", DirectionReference.Compass);
    var merged = GameDirectionLexicon.MergeEntries(new[] { original, other }, null, new[] { replacement });
    Expect(merged.Count == 2 && merged.Contains(replacement with { Phrase = "X+" }) && merged.Contains(other),
        true, "later entries override earlier entries by trimmed case-insensitive phrase");

    Expect(GameDirectionLexicon.ResolveWithProfile("沿着 x+ 走", "mc")
        is { Keyword: "X+", Angle: 90, Reference: DirectionReference.Compass }, true, "Minecraft X+ is east");
    Expect(GameDirectionLexicon.ResolveWithProfile("朝 Z- 前进", "Minecraft")
        is { Keyword: "Z-", Angle: 0, Reference: DirectionReference.Compass }, true, "Minecraft Z- is north");
    Expect(GameDirectionLexicon.ResolveWithProfile("去锚点右侧", "原神")
        is { Keyword: "锚点右侧", Angle: 90, Reference: DirectionReference.Map }, true, "Genshin landmark bearing");
    Expect(GameDirectionLexicon.ResolveWithProfile("注意正西九点", "fps_clock")
        is { Keyword: "正西九点", Angle: 270, Reference: DirectionReference.Compass }, true, "FPS clock bearing");
    Expect(GameDirectionLexicon.ResolveWithProfile("去锚点右侧", "genshin", requireMinimapMention: true) is null,
        true, "profile resolution preserves the minimap filter");
    Expect(GameDirectionLexicon.ResolveWithProfile("沿着 X+ 走", "mc", userOverrides: new[] { replacement })
        is { Angle: 45, Reference: DirectionReference.Map }, true, "user override wins over the game preset");

    var extra = new GameLexiconProfile("custom", "Custom Game", new[] { "cg" }, new[] { original, replacement });
    var serialized = GameDirectionLexicon.SerializeProfiles(new[] { extra });
    var restored = GameDirectionLexicon.DeserializeProfiles(serialized).Single();
    Expect(serialized.Contains("\"Reference\":\"Compass\"") && serialized.Contains("\"Reference\":\"Map\"") &&
        restored.GameId == extra.GameId && restored.DisplayName == extra.DisplayName &&
        restored.Aliases.SequenceEqual(extra.Aliases) && restored.Entries.SequenceEqual(extra.Entries),
        true, "profile JSON round-trips entries and uses named direction references");
    Expect(GameDirectionLexicon.ResolveWithProfile("go x+", "CG", extraProfiles: new[] { restored })
        is { Angle: 45 }, true, "deserialized extra profiles can resolve directions by alias");
    Expect(GameDirectionLexicon.DeserializeProfiles(null).Count == 0 &&
        GameDirectionLexicon.DeserializeProfiles(" ").Count == 0, true, "blank profile JSON returns empty");

    foreach (var invalidJson in new[] { "[", "{}", serialized.Replace("\"Compass\"", "\"Invalid\"") })
    {
        try
        {
            GameDirectionLexicon.DeserializeProfiles(invalidJson);
            throw new Exception("invalid game direction profile JSON: expected FormatException");
        }
        catch (FormatException)
        {
        }
    }
}

TestVideoChapterService();
TestGameDirectionLexicon();
Console.WriteLine("Video chapter and game direction lexicon tests passed.");

void TestDatabaseMigrationValidator()
{
    var schema = DatabaseMigrationValidator.GetExpectedV6Schema();
    Expect(schema.Count == 11 && schema.Keys.ToHashSet().SetEquals(BackupSnapshotValidator.BackupTables),
        true, "v6 schema contains exactly the 11 backup tables");
    Expect(schema["bookmarks"].SetEquals(["id", "game_id", "title", "url", "favicon_url", "tags", "notes",
        "is_favorite", "created_at", "updated_at", "folder_id", "game_config_id"]) &&
        schema["hotkey_profiles"].Contains("game_config_id"), true, "v6 schema includes migrated columns");
    Expect(DatabaseMigrationValidator.ValidateSchema(schema, 6) is { TargetVersion: 6, Ok: true, Mismatches.Count: 0 },
        true, "exact v6 schema passes validation");

    var upperCaseSchema = schema.ToDictionary(table => table.Key.ToUpperInvariant(),
        table => (IReadOnlySet<string>)table.Value.Select(column => column.ToUpperInvariant()).ToHashSet());
    Expect(DatabaseMigrationValidator.ValidateSchema(upperCaseSchema) is { Ok: true, Mismatches.Count: 0 },
        true, "v6 validation ignores table and column casing");

    var driftedSchema = schema.ToDictionary(table => table.Key, table => table.Value);
    driftedSchema.Remove("game_workspaces");
    driftedSchema["legacy_table"] = new HashSet<string> { "id" };
    driftedSchema["bookmarks"] = schema["bookmarks"].Where(column => column != "folder_id").Append("legacy_folder").ToHashSet();
    var report = DatabaseMigrationValidator.ValidateSchema(driftedSchema, 5);
    Expect(report is { TargetVersion: 6, Ok: false, Mismatches.Count: 5 } &&
        report.Mismatches.Any(m => m is { Table: "game_workspaces", Kind: "MissingTable" }) &&
        report.Mismatches.Any(m => m is { Table: "legacy_table", Kind: "UnexpectedTable" }) &&
        report.Mismatches.Any(m => m is { Table: "bookmarks", Kind: "MissingColumn", Detail: "folder_id" }) &&
        report.Mismatches.Any(m => m is { Table: "bookmarks", Kind: "UnexpectedColumn", Detail: "legacy_folder" }) &&
        report.Mismatches.Any(m => m is { Table: "settings", Kind: "VersionMismatch" }),
        true, "v6 validation reports table, column, and version mismatches");

    var fullPlan = DatabaseMigrationValidator.PlanMissingMigrationSteps(0);
    var afterV3 = DatabaseMigrationValidator.PlanMissingMigrationSteps(3);
    Expect(fullPlan.Select(step => step.Split(' ', 2)[0]).SequenceEqual(["v1", "v3", "v4", "v5", "v6"]) &&
        afterV3.SequenceEqual(fullPlan.Skip(2)) && DatabaseMigrationValidator.PlanMissingMigrationSteps(6).Count == 0,
        true, "migration plan lists only the ordered steps after the starting version");

    var snapshot = new BackupSnapshot
    {
        Tables = schema.ToDictionary(table => table.Key, table => new BackupTableData { Columns = table.Value.ToList() })
    };
    snapshot.Tables["settings"].Columns = ["key", "value"];
    snapshot.Tables["settings"].Rows.Add([
        JsonSerializer.SerializeToElement("db_version"), JsonSerializer.SerializeToElement("6")]);
    DatabaseMigrationValidator.CrossCheckBackupCompatibility(snapshot, schema);

    try
    {
        // This backup matches the synthetic schema used by the backup validator tests.
        DatabaseMigrationValidator.CrossCheckBackupCompatibility(CreateBackupSnapshot(), backupSchema);
    }
    catch (InvalidDataException)
    {
        return;
    }

    throw new Exception("backup compatibility with schema drift: expected InvalidDataException");
}

TestDatabaseMigrationValidator();
Console.WriteLine("Database migration validator tests passed.");

static void TestAudioPipelineCoordinator()
{
    using var coordinator = new AudioPipelineCoordinator(maxQueuedFrames: 2);
    var monoFormat = new AudioFormatSpec(16000, 1, 16, false);
    byte[] first = [1, 0];
    byte[] second = [2, 0];
    byte[] third = [3, 0];

    Expect(!coordinator.SubmitRawAudio(first, first.Length, out var unconfigured) && unconfigured is null &&
        coordinator.GetStats() is { FramesSubmitted: 1, FramesEnqueued: 0, QueuedFrames: 0 },
        true, "submissions before format configuration are counted and rejected");

    coordinator.ConfigureFormat(new AudioFormatSpec(48000, 2, 32, true));
    var stereo = new byte[3 * 2 * sizeof(float)];
    Expect(coordinator.SubmitRawAudio(stereo, stereo.Length, out var resampled) && resampled is { Length: sizeof(short) },
        true, "48 kHz stereo float32 is accepted and resampled to 16 kHz mono PCM16");
    coordinator.ConfigureFormat(new AudioFormatSpec(48000, 2, 32, true));
    Expect(coordinator.GetStats() is { FormatTransitions: 1, QueuedFrames: 1 },
        true, "configuring an equal format preserves queued audio and the transition count");
    coordinator.ConfigureFormat(monoFormat);
    Expect(coordinator.CurrentFormat == monoFormat && coordinator.GetStats() is { FormatTransitions: 2, QueuedFrames: 0 } &&
        !coordinator.TryDequeueResampled(out _), true, "changing format flushes the queue and counts the transition");

    Expect(coordinator.SubmitRawAudio(first, first.Length, out _), true, "PCM16 audio is queued before pausing");
    coordinator.SetPlaybackState(true);
    Expect(coordinator.IsPaused && coordinator.GetStats() is { IsPaused: true, QueuedFrames: 0 } &&
        !coordinator.TryDequeueResampled(out _), true, "pausing clears queued audio");
    Expect(!coordinator.SubmitRawAudio(first, first.Length, out var paused) && paused is null,
        true, "new audio is rejected while paused");
    coordinator.SetPlaybackState(false);
    Expect(!coordinator.IsPaused && coordinator.SubmitRawAudio(first, first.Length, out var resumed) &&
        resumed is not null && resumed.SequenceEqual(first), true, "resuming accepts new PCM16 audio");

    Expect(coordinator.SubmitRawAudio(second, second.Length, out _) &&
        coordinator.SubmitRawAudio(third, third.Length, out _), true, "the bounded queue accepts the newest frames");
    Expect(coordinator.GetStats() is { FramesDropped: 1, QueuedFrames: 2 } &&
        coordinator.TryDequeueResampled(out var oldest) && oldest.SequenceEqual(second) &&
        coordinator.TryDequeueResampled(out var newest) && newest.SequenceEqual(third) &&
        !coordinator.TryDequeueResampled(out _), true, "overflow drops the oldest frame and preserves FIFO order");

    var initialToken = coordinator.CurrentToken;
    coordinator.SubmitRawAudio(first, first.Length, out _);
    var startedToken = coordinator.BeginGeneration();
    Expect(initialToken.IsCancellationRequested && !startedToken.IsCancellationRequested &&
        coordinator.CurrentToken == startedToken &&
        coordinator.GetStats() is { Generation: 1, GenerationRestarts: 1, QueuedFrames: 0 },
        true, "beginning a generation cancels the previous token and flushes queued audio");

    coordinator.SubmitRawAudio(first, first.Length, out _);
    coordinator.CancelCurrentGeneration();
    var afterCancel = coordinator.CurrentToken;
    Expect(startedToken.IsCancellationRequested && !afterCancel.IsCancellationRequested &&
        coordinator.GetStats() is { Generation: 2, GenerationRestarts: 2, QueuedFrames: 0 },
        true, "cancelling the current generation advances the generation and flushes queued audio");

    coordinator.SubmitRawAudio(first, first.Length, out _);
    coordinator.OnSeek();
    Expect(afterCancel.IsCancellationRequested && !coordinator.CurrentToken.IsCancellationRequested &&
        coordinator.CurrentGeneration == 3 &&
        coordinator.GetStats() is { Generation: 3, GenerationRestarts: 3, QueuedFrames: 0 },
        true, "seeking cancels the previous token and starts a fresh generation with an empty queue");
}

static void TestAudioPipelineConcurrency()
{
    const int frameCount = 256;
    using var coordinator = new AudioPipelineCoordinator(maxQueuedFrames: frameCount);
    coordinator.ConfigureFormat(new AudioFormatSpec(16000, 1, 16, false));
    using var start = new Barrier(2);
    using var producerDone = new ManualResetEventSlim();
    var received = new List<int>();

    var producer = new Thread(() =>
    {
        var buffer = new byte[sizeof(short)];
        start.SignalAndWait();
        for (short sample = 0; sample < frameCount; sample++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(buffer, sample);
            coordinator.SubmitRawAudio(buffer, buffer.Length, out _);
        }

        producerDone.Set();
    }) { IsBackground = true };

    var consumer = new Thread(() =>
    {
        start.SignalAndWait();
        while (!producerDone.IsSet || coordinator.GetStats().QueuedFrames > 0)
        {
            if (coordinator.TryDequeueResampled(out var pcm))
                received.Add(BinaryPrimitives.ReadInt16LittleEndian(pcm));
            else
                Thread.Yield();
        }
    }) { IsBackground = true };

    producer.Start();
    consumer.Start();
    Expect(producer.Join(5000), true, "the audio producer finishes");
    Expect(consumer.Join(5000), true, "the audio consumer drains the queue and finishes");
    Expect(received.SequenceEqual(Enumerable.Range(0, frameCount)), true, "concurrent submissions are read in FIFO order");
    Expect(coordinator.GetStats() is { FramesSubmitted: frameCount, FramesEnqueued: frameCount, FramesDropped: 0, QueuedFrames: 0 },
        true, "concurrent production and consumption account for every frame");
}

TestAudioPipelineCoordinator();
TestAudioPipelineConcurrency();
Console.WriteLine("Audio pipeline coordinator tests passed.");

static void TestWorkspaceLayoutService()
{
    var presets = WorkspaceLayoutService.GetBuiltInPresets();
    Expect(presets.Count == 4 && presets.Select(preset => preset.PresetId).ToHashSet()
        .SetEquals(["desktop", "ultrawide", "compact", "split"]), true, "all four workspace presets are present");
    foreach (var preset in presets)
    {
        Expect(!string.IsNullOrWhiteSpace(preset.DisplayName) && preset.Panels.Count == 4 &&
            preset.Panels.Select(panel => panel.PanelId).ToHashSet().SetEquals(["toolbar", "subtitle", "direction", "webview"]) &&
            preset.Panels.All(panel => panel.Width > 0 && panel.Height > 0),
            true, $"{preset.PresetId} contains all four panels with usable dimensions");
    }

    var primary = new ScreenRect(0, 40, 1920, 1000);
    var secondary = new ScreenRect(1920, 120, 1600, 900);
    var profile = new WorkspaceLayoutProfile("custom", "Custom layout",
    [
        new("toolbar", 100, 80, 400, 60),
        new("direction", 400, 320, 240, 160, Visible: false, DpiScale: 2.0)
    ]);
    var scaled = WorkspaceLayoutService.RemapToMonitors(profile, [primary], targetDpiScale: 1.5);
    Expect(scaled.PresetId == profile.PresetId && scaled.DisplayName == profile.DisplayName &&
        scaled.Panels.SequenceEqual([
            new PanelLayout("toolbar", 150, 120, 600, 90, DpiScale: 1.5),
            new PanelLayout("direction", 300, 240, 180, 120, Visible: false, DpiScale: 1.5)
        ]), true, "remapping scales position and size from each panel's DPI and preserves visibility");

    var savedPanel = new PanelLayout("webview", 2500, 150, 800, 600);
    var secondaryLayout = profile with { Panels = [savedPanel] };
    Expect(WorkspaceLayoutService.RemapToMonitors(secondaryLayout, [primary, secondary]).Panels.Single() == savedPanel,
        true, "a panel on a connected secondary display keeps its bounds");
    Expect(WorkspaceLayoutService.RemapToMonitors(secondaryLayout, [primary]).Panels.Single() ==
        (savedPanel with { X = primary.Right - savedPanel.Width }),
        true, "disconnecting the secondary display moves the panel fully onto the primary display");

    var restored = WorkspaceLayoutService.DeserializeLayout(WorkspaceLayoutService.SerializeLayout(scaled));
    Expect(restored.PresetId == scaled.PresetId && restored.DisplayName == scaled.DisplayName &&
        restored.Panels.SequenceEqual(scaled.Panels), true, "workspace layout JSON round-trips all fields");

    foreach (var invalidJson in new string?[]
    {
        null, "", " ", "null", "{", "[]", """{"Panels":[]}""", """{"PresetId":"custom"}""",
        """{"PresetId":"custom","Panels":null}"""
    })
    {
        try
        {
            WorkspaceLayoutService.DeserializeLayout(invalidJson);
            throw new Exception("invalid workspace layout JSON: expected FormatException");
        }
        catch (FormatException)
        {
        }
    }
}

TestWorkspaceLayoutService();
Console.WriteLine("Workspace layout service tests passed.");

static void TestHotkeyConflictAnalyzer()
{
    Expect(HotkeyConflictAnalyzer.NormalizeChord(" win + SHift + cTrL + aLt + f ") == "Ctrl+Alt+Shift+Win+F" &&
        HotkeyConflictAnalyzer.NormalizeChord("Alt + Control + DELETE") == "Ctrl+Alt+Del",
        true, "hotkey chords normalize spacing, casing, and modifier order");

    var profile = new HotkeyProfile
    {
        Bindings =
        [
            new() { ActionName = "security", DisplayText = "alt + ctrl + del" },
            new() { ActionName = "lock", DisplayText = "win+l" },
            new() { ActionName = "close", DisplayText = "alt+f4" },
            new() { ActionName = "switch", DisplayText = " alt + tab " },
            new() { ActionName = "desktop", DisplayText = "win+d" },
            new() { ActionName = "run", DisplayText = "win+r" },
            new() { ActionName = "find", DisplayText = "CTRL+f" },
            new() { ActionName = "search", DisplayText = " ctrl + F " },
            new() { ActionName = "quick", DisplayText = " f " },
            new() { ActionName = "alternate", DisplayText = "shift+f" },
            new() { ActionName = "unset", DisplayText = "  " },
            new() { ActionName = "missing-key", DisplayText = "Ctrl+ " },
            new() { ActionName = "unrelated", DisplayText = "Ctrl+L" }
        ]
    };
    var report = HotkeyConflictAnalyzer.Analyze(profile);
    Expect(report is { BindingCount: 13, DuplicateChordCount: 1, OsReservedCount: 6, ShadowingCount: 2 },
        true, "hotkey report counts bindings, distinct chords, and shadowing pairs");

    var reserved = report.Advisories.Where(advisory => advisory.Code == "OS_RESERVED").ToArray();
    Expect(reserved.Where(advisory => advisory.Severity == HotkeyAdvisorySeverity.Critical)
            .Select(advisory => advisory.Chord).SequenceEqual(["Ctrl+Alt+Del", "Win+L"]) &&
        reserved.Where(advisory => advisory.Severity == HotkeyAdvisorySeverity.Warning)
            .Select(advisory => advisory.Chord).SequenceEqual(["Alt+F4", "Alt+Tab", "Win+D", "Win+R"]),
        true, "all six Windows shortcuts have the expected severity");

    var duplicate = report.Advisories.Single(advisory => advisory.Code == "DUPLICATE_CHORD");
    Expect(duplicate is { Severity: HotkeyAdvisorySeverity.Info, Chord: "Ctrl+F" } &&
        duplicate.Actions.SequenceEqual(["find", "search"]), true, "legal duplicate lists every action");

    var shadowing = report.Advisories.Where(advisory => advisory.Code == "MODIFIER_SHADOWING").ToArray();
    Expect(shadowing.All(advisory => advisory.Severity == HotkeyAdvisorySeverity.Warning) &&
        shadowing.Single(advisory => advisory.Chord == "Ctrl+F").Actions.SequenceEqual(["quick", "find", "search"]) &&
        shadowing.Single(advisory => advisory.Chord == "Shift+F").Actions.SequenceEqual(["quick", "alternate"]),
        true, "each modified chord warns about its shared single key and lists the affected actions");

    var empty = report.Advisories.Where(advisory => advisory.Code == "EMPTY_BINDING").ToArray();
    Expect(empty.All(advisory => advisory is { Severity: HotkeyAdvisorySeverity.Warning, Chord: "" }) &&
        empty.Select(advisory => advisory.Actions.Single()).SequenceEqual(["unset", "missing-key"]),
        true, "blank chords and chords without a base key warn for each binding");

    var markdown = HotkeyConflictAnalyzer.FormatMarkdown(report);
    Expect(markdown.StartsWith("# Hotkey Audit", StringComparison.Ordinal) && markdown.Contains("**Bindings** 13") &&
        markdown.Contains("**Info** `DUPLICATE_CHORD` `Ctrl+F`") && markdown.Contains("find, search") &&
        markdown.Contains("(empty)"), true, "Markdown shows the summary, advisory details, and actions");
    Expect(HotkeyConflictAnalyzer.FormatMarkdown(HotkeyConflictAnalyzer.Analyze(new HotkeyProfile()))
        .Contains("No advisories."), true, "Markdown describes an empty report");

    using var json = JsonDocument.Parse(HotkeyConflictAnalyzer.ToJson(report));
    var root = json.RootElement;
    var serializedAdvisories = root.GetProperty("Advisories");
    var serializedDuplicate = serializedAdvisories.EnumerateArray()
        .Single(advisory => advisory.GetProperty("Code").GetString() == "DUPLICATE_CHORD");
    Expect(root.GetProperty("BindingCount").GetInt32() == 13 && serializedAdvisories.GetArrayLength() == 11 &&
        serializedDuplicate.GetProperty("Severity").GetString() == "Info" &&
        serializedDuplicate.GetProperty("Chord").GetString() == "Ctrl+F" &&
        serializedDuplicate.GetProperty("Actions").EnumerateArray().Select(action => action.GetString())
            .SequenceEqual(["find", "search"]), true, "JSON serializes report counts, named severity, chord, and actions");
}

TestHotkeyConflictAnalyzer();
Console.WriteLine("Hotkey conflict analyzer tests passed.");

static void TestSubtitleExporter()
{
    var subtitles = new SubtitleData
    {
        Items =
        [
            new() { From = 12.345, To = 15.006, Content = "  往东北走\n上楼  " },
            new() { From = 3661.007, To = 3662.09, Content = "Open the door" }
        ]
    };

    var srt = SubtitleExporter.ToSrt(subtitles);
    var vtt = SubtitleExporter.ToVtt(subtitles);
    Expect(srt == "1\n00:00:12,345 --> 00:00:15,006\n  往东北走\n上楼  \n\n" +
        "2\n01:01:01,007 --> 01:01:02,090\nOpen the door\n\n",
        true, "SRT numbers the cues and uses comma-separated milliseconds");
    Expect(vtt == "WEBVTT\n\n00:00:12.345 --> 00:00:15.006\n  往东北走\n上楼  \n\n" +
        "01:01:01.007 --> 01:01:02.090\nOpen the door\n\n",
        true, "WebVTT includes its header and uses period-separated milliseconds");

    foreach (var newline in new[] { "\n", "\r\n" })
    {
        ExpectCues(SubtitleExporter.ParseSrt(srt.Replace("\n", newline)), "SRT", newline);
        ExpectCues(SubtitleExporter.ParseVtt(vtt.Replace("\n", newline)), "WebVTT", newline);
    }

    var styledCue = SubtitleExporter.ParseVtt("\uFEFFWEBVTT example\r\n\r\nNOTE intro\r\nignored\r\n\r\n" +
        "first-cue\r\n00:12.345 --> 00:15.006 align:start\r\nfirst line\r\nsecond line");
    Expect(styledCue.Items.Count == 1 && styledCue.Items[0] is
        { From: 12.345, To: 15.006, Content: "first line\nsecond line" },
        true, "WebVTT parses short timestamps and handles cue identifiers, settings, and notes");

    const string videoUrl = "https://www.bilibili.com/video/BV1xx411c7mD?p=2&t=1#reply";
    var markdown = SubtitleExporter.ToMarkdown(subtitles, videoUrl);
    Expect(markdown == "- [00:00:12.345](https://www.bilibili.com/video/BV1xx411c7mD?p=2&t=12#reply) **[东北]** 往东北走 上楼\n" +
        "- [01:01:01.007](https://www.bilibili.com/video/BV1xx411c7mD?p=2&t=3661#reply) Open the door\n",
        true, "Markdown links timestamps and adds direction badges to trimmed cue text");
    Expect(SubtitleExporter.ToMarkdown(subtitles, "invalid URL", includeDirections: false) ==
        "- 00:00:12.345 往东北走 上楼\n- 01:01:01.007 Open the door\n",
        true, "Markdown supports plain timestamps and disabled direction badges");

    foreach (var empty in new SubtitleData?[] { null, new() })
    {
        Expect(SubtitleExporter.ToSrt(empty) == "" && SubtitleExporter.ToVtt(empty) == "WEBVTT\n\n" &&
            SubtitleExporter.ToMarkdown(empty) == "", true, "empty subtitle exports remain valid");
    }

    foreach (var blank in new string?[] { null, "", " \r\n" })
    {
        Expect(SubtitleExporter.ParseSrt(blank).Items.Count == 0 && SubtitleExporter.ParseVtt(blank).Items.Count == 0,
            true, "null and blank subtitle inputs parse as empty");
    }
    Expect(SubtitleExporter.ParseVtt("WEBVTT\n\n").Items.Count == 0, true, "a WebVTT header without cues parses as empty");

    void ExpectCues(SubtitleData parsed, string format, string newline)
    {
        Expect(parsed.Items.Select(item => (item.From, item.To, item.Content))
            .SequenceEqual(subtitles.Items.Select(item => (item.From, item.To, item.Content))),
            true, $"{format} round-trips exact times and cue text with {(newline == "\n" ? "LF" : "CRLF")}");
    }
}

TestSubtitleExporter();
Console.WriteLine("Subtitle exporter tests passed.");

static void TestGameWorkspaceSwitcher()
{
    var switcher = new GameWorkspaceSwitcher();
    var gameA = new GameConfig { Id = 10, GameName = "Game A" };
    var gameB = new GameConfig { Id = 20, GameName = "Game B" };
    var older = new DateTime(2026, 1, 1);
    var newer = older.AddDays(1);
    var monitor = new ScreenRect(0, 40, 1920, 1000);
    var gameLayout = new WorkspaceLayoutProfile("game:10", "Game A layout",
        [new("webview", 2500, 100, 400, 200)]);
    var defaultLayout = new WorkspaceLayoutProfile("custom", "Default layout",
        [new("toolbar", 100, 80, 400, 60)]);
    const string videoUrl = "https://www.bilibili.com/video/BV1xx411c7mD";

    var desktopRequest = new WorkspaceSwitchRequest(
        ActiveGame: null,
        DefaultHotkeys:
        [
            new() { ActionName = "open", VirtualKey = 65 },
            new() { ActionName = "close", VirtualKey = 66 },
            new() { ActionName = "toggle", VirtualKey = 67 }
        ],
        GameHotkeyProfiles:
        [
            new() { GameId = 10, Bindings = [new() { ActionName = "open", VirtualKey = 75 }] },
            new()
            {
                GameConfigId = 10,
                Bindings =
                [
                    new() { ActionName = "open", VirtualKey = 70 },
                    new() { ActionName = "close", VirtualKey = 0 }
                ]
            },
            new() { GameId = 20, Bindings = [new() { ActionName = "open", VirtualKey = 80 }] }
        ],
        SavedLayouts: [gameLayout],
        DefaultLayout: null,
        Monitors: [monitor],
        TargetDpiScale: 1.5,
        Bookmarks:
        [
            new() { Id = 5, GameConfigId = 10, IsFavorite = true, UpdatedAt = newer },
            new() { Id = 2, GameConfigId = 10, GameId = 20, UpdatedAt = newer.AddDays(1) },
            new() { Id = 4, GameId = 10, IsFavorite = true, UpdatedAt = older },
            new() { Id = 3, GameConfigId = 10, IsFavorite = true, UpdatedAt = newer },
            new() { Id = 6, GameConfigId = 20, GameId = 10 },
            new() { Id = 1 }
        ],
        LastVideoUrl: null,
        LastVideoSeconds: 0,
        LastVideoDurationSeconds: 0);

    var desktop = switcher.SwitchTo(desktopRequest);
    Expect(desktop is { GameConfigId: null, GameName: "Desktop", WasChanged: true, ResumeVideoUrl: null } &&
        switcher.CurrentGameConfigId is null && desktop.Layout.PresetId == "desktop" &&
        desktop.EffectiveHotkeys.Select(binding => binding.VirtualKey).SequenceEqual([65, 66, 67]) &&
        desktop.ScopedBookmarks.Select(bookmark => bookmark.Id).SequenceEqual([1]),
        true, "the first desktop switch uses default hotkeys, the built-in layout, and desktop bookmarks");
    Expect(switcher.SwitchTo(desktopRequest).WasChanged, false, "repeating the desktop switch reports no change");
    Expect(switcher.SwitchTo(desktopRequest, forceRefresh: true).WasChanged, true, "forcing a desktop refresh reports a change");

    var gameARequest = desktopRequest with
    {
        ActiveGame = gameA,
        DefaultLayout = defaultLayout,
        LastVideoUrl = videoUrl + "?p=2",
        LastVideoSeconds = 42.75,
        LastVideoDurationSeconds = 120
    };
    var gameAPlan = switcher.SwitchTo(gameARequest);
    Expect(gameAPlan is { GameConfigId: 10, GameName: "Game A", WasChanged: true } && switcher.CurrentGameConfigId == 10 &&
        gameAPlan.EffectiveHotkeys.Select(binding => binding.VirtualKey).SequenceEqual([70, 0, 67]),
        true, "Game A prefers the GameConfigId profile, preserves disabled bindings, and inherits missing bindings");
    Expect(gameAPlan.Layout.PresetId == "game:10" && gameAPlan.Layout.Panels.Single() ==
        new PanelLayout("webview", 1320, 150, 600, 300, DpiScale: 1.5),
        true, "Game A uses its saved layout and remaps the panel inside the monitor bounds at the target DPI");
    Expect(gameAPlan.ScopedBookmarks.Select(bookmark => bookmark.Id).SequenceEqual([3, 5, 4, 2]),
        true, "Game A includes current and legacy bookmarks ordered by favorite, update time, and ID");
    Expect(gameAPlan.ResumeVideoUrl == videoUrl + "?p=2&t=42", true, "eligible Bilibili progress adds a timestamp");

    var namedLayout = gameLayout with { PresetId = "GAME A" };
    var namedPlan = switcher.SwitchTo(gameARequest with { SavedLayouts = [namedLayout] });
    Expect(!namedPlan.WasChanged && namedPlan.Layout.PresetId == namedLayout.PresetId,
        true, "a repeated game switch still computes the plan and matches a preset by name ignoring case");

    var gameBRequest = gameARequest with { ActiveGame = gameB, LastVideoUrl = videoUrl + "?t=30" };
    var gameBPlan = switcher.SwitchTo(gameBRequest);
    Expect(gameBPlan is { GameConfigId: 20, GameName: "Game B", WasChanged: true } && switcher.CurrentGameConfigId == 20 &&
        gameBPlan.EffectiveHotkeys.Select(binding => binding.VirtualKey).SequenceEqual([80, 66, 67]) &&
        gameBPlan.Layout.PresetId == defaultLayout.PresetId &&
        gameBPlan.ScopedBookmarks.Select(bookmark => bookmark.Id).SequenceEqual([6]),
        true, "Game B uses the legacy hotkey profile, the default layout, and its own bookmarks");
    Expect(gameBPlan.ResumeVideoUrl is null, true, "an explicit timestamp suppresses automatic resume");
    var nearEndPlan = switcher.SwitchTo(gameBRequest with { LastVideoUrl = videoUrl, LastVideoSeconds = 115 });
    Expect(!nearEndPlan.WasChanged && nearEndPlan.ResumeVideoUrl is null, true, "near-complete progress suppresses automatic resume");

    var restoredDesktop = switcher.SwitchTo(desktopRequest);
    Expect(restoredDesktop.WasChanged && switcher.CurrentGameConfigId is null && restoredDesktop.Layout.PresetId == "desktop" &&
        restoredDesktop.EffectiveHotkeys.Select(binding => binding.VirtualKey).SequenceEqual([65, 66, 67]) &&
        restoredDesktop.ScopedBookmarks.Select(bookmark => bookmark.Id).SequenceEqual([1]),
        true, "returning to desktop restores default hotkeys, the built-in layout, and desktop bookmarks");

    switcher.SwitchTo(gameARequest);
    switcher.Reset();
    Expect(switcher.CurrentGameConfigId is null && switcher.SwitchTo(desktopRequest).WasChanged,
        true, "reset clears the active game and makes the next desktop switch report a change");
}

TestGameWorkspaceSwitcher();
Console.WriteLine("Game workspace switcher tests passed.");
