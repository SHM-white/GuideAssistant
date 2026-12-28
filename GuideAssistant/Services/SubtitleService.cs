using Serilog;

namespace GuideAssistant.Services;

public class SubtitleService
{
    private readonly BilibiliApi _bilibiliApi;
    private readonly SpeechRecognitionService _speechRecognition;
    private ISubtitleProvider? _activeProvider;
    private Action<string>? _activeProviderSubtitleChanged;
    private Action<string>? _activeProviderDirectionDetected;
    private Action<string>? _activeSpeechRecognized;
    private Microsoft.Web.WebView2.Core.CoreWebView2? _coreWebView;
    private double _currentTime;
    private long _subtitleSessionGeneration;
    private string? _currentVideoKey;
    private readonly Dictionary<string, SubtitleData> _subtitleCache = new();
    public event Action<string>? SubtitleChanged;
    public event Action<string>? DirectionWordDetected;

    /// <summary>Stores the most recent subtitle text from the active provider callback.</summary>
    private volatile string _lastProviderSubtitleText = "";

    /// <summary>
    /// When ON (default), direction arrows only appear when "小地图" or "地图" is
    /// mentioned in the same subtitle text, and "大地图" is suppressed.
    /// When OFF, all direction keywords trigger arrows unconditionally.
    /// Toggle via settings UI or hotkey (default: B key).
    /// </summary>
    public bool MinimapFilterEnabled { get; set; } = true;
    public SubtitleData? CurrentSubtitleData { get; private set; }

    public SubtitleService(BilibiliApi bilibiliApi, SpeechRecognitionService speechRecognition)
    {
        _bilibiliApi = bilibiliApi;
        _speechRecognition = speechRecognition;
    }

    public void SetCoreWebView(Microsoft.Web.WebView2.Core.CoreWebView2? wv) => _coreWebView = wv;

    public IReadOnlyList<SubtitleSearchHit> SearchCurrentSubtitles(
        string? query, int maxResults = 50, bool directionOnly = false) =>
        SubtitleSearchIndex.Search(CurrentSubtitleData, query, maxResults, directionOnly, MinimapFilterEnabled);

    public async Task LoadSubtitle(string url)
    {
        var bvid = BilibiliApi.ExtractBvid(url);
        if (bvid == null) return;

        var page = BilibiliApi.ExtractPartNumber(url);
        var videoKey = BilibiliApi.BuildVideoKey(bvid, page);
        var generation = System.Threading.Interlocked.Increment(ref _subtitleSessionGeneration);
        _currentVideoKey = videoKey;
        CurrentSubtitleData = null;

        try
        {
            DetachActiveSpeechRecognition();
            await StopSpeechRecognitionAsync();
            if (!IsCurrentSession(generation, videoKey)) return;

            await StopActiveProvider();
            if (!IsCurrentSession(generation, videoKey)) return;

            // Clear subtitle overlay after old sources are detached and stopped.
            _lastProviderSubtitleText = "";
            SubtitleChanged?.Invoke("");

            // Check cache first to avoid B站 API data inconsistency on repeated calls
            if (!_subtitleCache.TryGetValue(videoKey, out SubtitleData? data))
            {
                try
                {
                    data = await _bilibiliApi.GetSubtitle(url);
                    if (!IsCurrentSession(generation, videoKey)) return;
                    if (data != null && data.Items.Count > 0)
                    {
                        _subtitleCache[videoKey] = data;
                        Log.Information("SubtitleService: fetched and cached {Count} items for {VideoKey}", data.Items.Count, videoKey);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "SubtitleService: failed to fetch API CC for {Url}", url);
                }
            }
            else
            {
                Log.Information("SubtitleService: using cached {Count} items for {VideoKey}", data.Items.Count, videoKey);
            }
            if (!IsCurrentSession(generation, videoKey)) return;

            if (data != null && data.Items.Count > 0)
            {
                try
                {
                    var ccProvider = new BilibiliCcProvider(_bilibiliApi);
                    var started = await ccProvider.StartAsync(url, data);
                    if (!IsCurrentSession(generation, videoKey))
                    {
                        await ccProvider.StopAsync();
                        return;
                    }
                    if (started)
                    {
                        ActivateProvider(ccProvider, generation, videoKey);
                        CurrentSubtitleData = data;
                        Log.Information("SubtitleService: API CC mode active ({Count} items)", data.Items.Count);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "SubtitleService: API CC provider failed for {Url}", url);
                }
            }
            if (!IsCurrentSession(generation, videoKey)) return;

            CurrentSubtitleData = null;
            var domActive = false;
            // Tier 2: DOM CC provider (reads CC text from WebView2 DOM in real-time)
            if (_coreWebView != null)
            {
                try
                {
                    var domProvider = new DomCcProvider(_coreWebView);
                    var started = await domProvider.StartAsync(url);
                    if (!IsCurrentSession(generation, videoKey))
                    {
                        await domProvider.StopAsync();
                        return;
                    }
                    if (started)
                    {
                        ActivateProvider(domProvider, generation, videoKey);
                        domActive = true;
                        Log.Information("SubtitleService: DOM CC mode active (waiting for on-screen CC)");
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "SubtitleService: DOM CC provider failed for {Url}", url);
                }
            }
            if (!IsCurrentSession(generation, videoKey)) return;

            // Tier 3: Speech recognition (last resort)
            Action<string>? speechHandler = null;
            try
            {
                speechHandler = AttachSpeechRecognition(generation, videoKey);
                var speechStarted = await _speechRecognition.StartAsync();
                if (!IsCurrentSession(generation, videoKey))
                {
                    DetachSpeechRecognition(speechHandler);
                    return;
                }
                if (speechStarted)
                {
                    Log.Information("SubtitleService: Speech recognition mode active");
                }
                else
                {
                    DetachActiveSpeechRecognition();
                    if (domActive)
                    {
                        Log.Warning("SubtitleService: Speech recognition unavailable, DOM CC remains active");
                    }
                    else
                    {
                        SubtitleChanged?.Invoke("（无可用字幕源 — 请手动开启视频CC字幕）");
                    }
                }
            }
            catch (Exception ex)
            {
                if (speechHandler != null)
                    DetachSpeechRecognition(speechHandler);
                if (!IsCurrentSession(generation, videoKey)) return;
                if (domActive)
                {
                    Log.Warning(ex, "SubtitleService: Speech recognition unavailable while DOM CC remains active");
                }
                else
                {
                    Log.Warning(ex, "SubtitleService: Speech recognition unavailable");
                    SubtitleChanged?.Invoke("（无可用字幕源 — 请手动开启视频CC字幕）");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SubtitleService: LoadSubtitle failed for {Url}", url);
        }
    }

    /// <summary>
    /// Invalidate pending loads and detach caption/audio sources when the
    /// active page is no longer a supported video.
    /// </summary>
    public async Task StopSessionAsync()
    {
        var generation = System.Threading.Interlocked.Increment(ref _subtitleSessionGeneration);
        _currentVideoKey = null;
        CurrentSubtitleData = null;
        DetachActiveSpeechRecognition();

        try
        {
            await StopActiveProvider();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SubtitleService: failed to stop active provider");
        }
        await StopSpeechRecognitionAsync();

        // Do not clear captions that a newer session has already rendered.
        if (generation == System.Threading.Volatile.Read(ref _subtitleSessionGeneration))
        {
            _currentTime = 0;
            _lastProviderSubtitleText = "";
            SubtitleChanged?.Invoke("");
        }
    }

    private bool IsCurrentSession(long generation, string videoKey) => _subtitleSessionGeneration == generation && string.Equals(_currentVideoKey, videoKey, StringComparison.Ordinal);

    private void ActivateProvider(ISubtitleProvider provider, long generation, string videoKey)
    {
        Action<string> subtitleHandler = text =>
        {
            if (!ReferenceEquals(_activeProvider, provider) || !IsCurrentSession(generation, videoKey)) return;
            _lastProviderSubtitleText = text;
            SubtitleChanged?.Invoke(text);
        };
        Action<string> directionHandler = text =>
        {
            if (!ReferenceEquals(_activeProvider, provider) || !IsCurrentSession(generation, videoKey)) return;
            EmitDirection(text);
        };

        _activeProvider = provider;
        _activeProviderSubtitleChanged = subtitleHandler;
        _activeProviderDirectionDetected = directionHandler;
        provider.SubtitleChanged += subtitleHandler;
        provider.DirectionWordDetected += directionHandler;
    }

    private Action<string> AttachSpeechRecognition(long generation, string videoKey)
    {
        Action<string>? handler = null;
        handler = text =>
        {
            if (!ReferenceEquals(_activeSpeechRecognized, handler) || !IsCurrentSession(generation, videoKey)) return;
            OnSpeechRecognized(text);
        };

        _activeSpeechRecognized = handler;
        _speechRecognition.SpeechRecognized += handler;
        return handler;
    }

    private void DetachActiveSpeechRecognition()
    {
        if (_activeSpeechRecognized == null) return;
        DetachSpeechRecognition(_activeSpeechRecognized);
    }

    private void DetachSpeechRecognition(Action<string> handler)
    {
        _speechRecognition.SpeechRecognized -= handler;
        if (ReferenceEquals(_activeSpeechRecognized, handler))
            _activeSpeechRecognized = null;
    }

    public void OnSpeechRecognized(string text)
    {
        SubtitleChanged?.Invoke(text);
        CheckDirectionWords(text);
    }

    public void UpdateTime(double currentTime)
    {
        _currentTime = currentTime;
        if (_activeProvider != null)
        {
            _activeProvider.UpdateTime(currentTime);
        }
    }

    // All subtitle providers pass complete captions. Context is required to tell
    // map positions apart from camera-relative movement instructions.
    private void CheckDirectionWords(string text) => EmitDirection(text);

    private void EmitDirection(string text)
    {
        if (DirectionWords.TryResolve(text, MinimapFilterEnabled) != null)
            DirectionWordDetected?.Invoke(text);
    }

    /// <summary>Replace current provider with intercepted subtitle data (fetched from WebView2 fetch interceptor).</summary>
    public async Task ReplaceWithInterceptedAsync(string bvid, string jsonBody, int page = 1)
    {
        var normalizedPage = Math.Max(1, page);
        var videoKey = BilibiliApi.BuildVideoKey(bvid, normalizedPage);
        var generation = _subtitleSessionGeneration;
        if (!IsCurrentSession(generation, videoKey)) return;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(jsonBody);
            var body = doc.RootElement.GetProperty("body");
            var items = new List<SubtitleItem>();
            foreach (var item in body.EnumerateArray())
            {
                items.Add(new SubtitleItem
                {
                    From = item.GetProperty("from").GetDouble(),
                    To = item.GetProperty("to").GetDouble(),
                    Content = item.GetProperty("content").GetString() ?? ""
                });
            }
            var data = new SubtitleData { Page = normalizedPage, Items = items };
            if (!IsCurrentSession(generation, videoKey)) return;

            _subtitleCache[videoKey] = data;

            // Only replace if current provider is BilibiliCcProvider (API-based)
            if (_activeProvider is BilibiliCcProvider cc)
            {
                if (!IsCurrentSession(generation, videoKey) || !ReferenceEquals(_activeProvider, cc)) return;
                var started = await cc.StartAsync("", data);
                if (!IsCurrentSession(generation, videoKey) || !ReferenceEquals(_activeProvider, cc))
                {
                    await cc.StopAsync();
                    return;
                }
                if (started)
                {
                    CurrentSubtitleData = data;
                    Log.Information("SubtitleService: replaced with intercepted subtitle for {VideoKey}, {Count} items", videoKey, items.Count);
                }
            }
            else
            {
                // No active API provider yet — start one with intercepted data
                DetachActiveSpeechRecognition();
                await StopSpeechRecognitionAsync();
                if (!IsCurrentSession(generation, videoKey)) return;

                await StopActiveProvider();
                if (!IsCurrentSession(generation, videoKey)) return;

                var ccProvider = new BilibiliCcProvider(_bilibiliApi);
                var started = await ccProvider.StartAsync("", data);
                if (!IsCurrentSession(generation, videoKey))
                {
                    await ccProvider.StopAsync();
                    return;
                }
                if (started)
                {
                    ActivateProvider(ccProvider, generation, videoKey);
                    CurrentSubtitleData = data;
                    Log.Information("SubtitleService: started API CC mode from intercepted data for {VideoKey}, {Count} items", videoKey, items.Count);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SubtitleService: failed to replace with intercepted subtitle for {VideoKey}", videoKey);
        }
    }

    private async Task StopActiveProvider()
    {
        var provider = _activeProvider;
        var subtitleHandler = _activeProviderSubtitleChanged;
        var directionHandler = _activeProviderDirectionDetected;

        _activeProvider = null;
        _activeProviderSubtitleChanged = null;
        _activeProviderDirectionDetected = null;
        _lastProviderSubtitleText = "";

        if (provider != null)
        {
            if (subtitleHandler != null)
                provider.SubtitleChanged -= subtitleHandler;
            if (directionHandler != null)
                provider.DirectionWordDetected -= directionHandler;
            await provider.StopAsync();
        }
    }

    private async Task StopSpeechRecognitionAsync()
    {
        try
        {
            await _speechRecognition.StopAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "SubtitleService: failed to stop existing speech session");
        }
    }

    public void Dispose()
    {
        DetachActiveSpeechRecognition();
        _ = StopActiveProvider();
    }
}

