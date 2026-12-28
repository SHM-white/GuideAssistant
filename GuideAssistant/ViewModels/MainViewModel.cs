using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using GuideAssistant.Data;
using GuideAssistant.Models;
using GuideAssistant.Services;
using Serilog;

namespace GuideAssistant.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly TabManager _tabManager;
    private readonly HotkeyService _hotkeyService;
    private readonly WindowManager _windowManager;
    private readonly GameDetector _gameDetector;
    private readonly BookmarkService _bookmarkService;
    private readonly SubtitleService _subtitleService;
    private readonly DirectionService _directionService;
    private readonly HotkeyConfigManager _hotkeyConfigManager;
    private readonly WindowStateRepository _windowStateRepo;
    private readonly SettingsService _settings;

    private double _opacity = 0.9;
    private string _currentUrl = "https://www.bilibili.com";
    private string _currentTitle = "新标签页";
    private bool _isLoading;
    private bool _isSubtitleEnabled;
    private bool _isMiniMapEnabled;
    private bool _isMinimapFilterEnabled = true;
    private bool _isVisible = true;
    private bool _isCurrentUrlBookmarked;

    public double Opacity
    {
        get => _opacity;
        set
        {
            if (!double.IsFinite(value)) return;
            if (SetProperty(ref _opacity, Math.Clamp(value, 0.1, 1.0))) _settings.SetOpacity(_opacity);
        }
    }
    public string CurrentUrl { get => _currentUrl; set => SetProperty(ref _currentUrl, value); }
    public string CurrentTitle { get => _currentTitle; set => SetProperty(ref _currentTitle, value); }
    public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }

    public bool IsSubtitleEnabled
    {
        get => _isSubtitleEnabled;
        set
        {
            if (!SetProperty(ref _isSubtitleEnabled, value)) return;
            _settings.Set("display.subtitle", value);
            WeakReferenceMessenger.Default.Send(new OverlayToggleMessage("subtitle", value));
            WeakReferenceMessenger.Default.Send(new SubtitleSyncMessage(value));
        }
    }

    public bool IsMiniMapEnabled
    {
        get => _isMiniMapEnabled;
        set
        {
            if (!SetProperty(ref _isMiniMapEnabled, value)) return;
            _settings.Set("display.minimap", value);
            WeakReferenceMessenger.Default.Send(new OverlayToggleMessage("minimap", value));
        }
    }

    public bool IsMinimapFilterEnabled
    {
        get => _isMinimapFilterEnabled;
        set
        {
            if (SetProperty(ref _isMinimapFilterEnabled, value))
            {
                _settings.Set("display.minimapFilter", value);
                _subtitleService.MinimapFilterEnabled = value;
            }
        }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set { if (SetProperty(ref _isVisible, value)) WeakReferenceMessenger.Default.Send(new VisibilityChangedMessage(value)); }
    }

    public bool IsCurrentUrlBookmarked { get => _isCurrentUrlBookmarked; set => SetProperty(ref _isCurrentUrlBookmarked, value); }

    public IRelayCommand<string> NavigateToUrlCommand { get; }
    public IRelayCommand NavigateBackCommand { get; }
    public IRelayCommand NavigateForwardCommand { get; }
    public IRelayCommand NavigateRefreshCommand { get; }
    public IRelayCommand<string> SwitchToTabCommand { get; }
    public IRelayCommand AddTabCommand { get; }
    public IRelayCommand<string> CloseTabCommand { get; }
    public IRelayCommand AddBookmarkCommand { get; }

    public MainViewModel(
        TabManager tabManager, HotkeyService hotkeyService, WindowManager windowManager,
        GameDetector gameDetector, BookmarkService bookmarkService,
        SubtitleService subtitleService, DirectionService directionService,
        HotkeyConfigManager hotkeyConfigManager, WindowStateRepository windowStateRepo, SettingsService settings)
    {
        _tabManager = tabManager;
        _hotkeyService = hotkeyService;
        _windowManager = windowManager;
        _gameDetector = gameDetector;
        _bookmarkService = bookmarkService;
        _subtitleService = subtitleService;
        _directionService = directionService;
        _hotkeyConfigManager = hotkeyConfigManager;
        _windowStateRepo = windowStateRepo;
        _settings = settings;
        _isSubtitleEnabled = settings.GetBoolean("display.subtitle");
        _isMiniMapEnabled = settings.GetBoolean("display.minimap");
        _isMinimapFilterEnabled = settings.GetBoolean("display.minimapFilter", true);
        _opacity = settings.GetOpacity(windowStateRepo.Get("MainWindow")?.Opacity ?? 0.9);

        if (_tabManager.ActiveTab != null)
        {
            _currentUrl = _tabManager.ActiveTab.Url;
            _currentTitle = _tabManager.ActiveTab.Title;
        }

        NavigateToUrlCommand = new RelayCommand<string>(NavigateToUrl);
        NavigateBackCommand = new RelayCommand(NavigateBack);
        NavigateForwardCommand = new RelayCommand(NavigateForward);
        NavigateRefreshCommand = new RelayCommand(NavigateRefresh);
        SwitchToTabCommand = new RelayCommand<string>(SwitchToTab);
        AddTabCommand = new RelayCommand(AddTab);
        CloseTabCommand = new RelayCommand<string>(CloseTab);
        AddBookmarkCommand = new RelayCommand(AddBookmark);
    }

    public TabManager TabManager => _tabManager;
    public SubtitleService SubtitleService => _subtitleService;
    public DirectionService DirectionService => _directionService;

    private void NavigateToUrl(string? url)
    {
        if (url == null || _tabManager.ActiveTab == null) return;
        _tabManager.ActiveTab.Url = url;
        CurrentUrl = url;
        IsCurrentUrlBookmarked = _bookmarkService.IsUrlBookmarked(url);
        // The active WebView navigation callback owns subtitle session creation.
        // Do not load a second subtitle session for the same request.
        WeakReferenceMessenger.Default.Send(new WebViewNavigateMessage(url));
    }

    private void NavigateBack() => WeakReferenceMessenger.Default.Send(new WebViewActionMessage(WebViewAction.GoBack));
    private void NavigateForward() => WeakReferenceMessenger.Default.Send(new WebViewActionMessage(WebViewAction.GoForward));
    private void NavigateRefresh() => WeakReferenceMessenger.Default.Send(new WebViewActionMessage(WebViewAction.Refresh));

    private void SwitchToTab(string? tabId)
    {
        if (tabId == null) return;
        var tab = _tabManager.Tabs.FirstOrDefault(t => t.Id == tabId);
        if (tab == null) return;
        _tabManager.ActiveTab = tab;
        CurrentUrl = tab.Url;
        CurrentTitle = tab.Title;
        IsCurrentUrlBookmarked = _bookmarkService.IsUrlBookmarked(tab.Url);
        WeakReferenceMessenger.Default.Send(new SwitchTabMessage(tab));
    }

    private void AddTab() { var tab = _tabManager.AddTab(); SwitchToTab(tab.Id); }

    private void CloseTab(string? tabId)
    {
        if (tabId == null) return;
        // Remove the visual element while the cache still holds its WebView.
        WeakReferenceMessenger.Default.Send(new TabClosedMessage(tabId));
        _tabManager.CloseTab(tabId);
        if (_tabManager.ActiveTab != null)
        {
            CurrentUrl = _tabManager.ActiveTab.Url;
            CurrentTitle = _tabManager.ActiveTab.Title;
            IsCurrentUrlBookmarked = _bookmarkService.IsUrlBookmarked(CurrentUrl);
            WeakReferenceMessenger.Default.Send(new SwitchTabMessage(_tabManager.ActiveTab));
        }
    }

    private void AddBookmark()
    {
        var url = _tabManager.GetBookmarkUrl();
        var title = _tabManager.GetBookmarkTitle();
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(title)) return;
        if (_bookmarkService.IsUrlBookmarked(url)) return;
        int? gameId = ResolveForegroundGameId();
        _bookmarkService.QuickAdd(title, url, gameConfigId: gameId);
        IsCurrentUrlBookmarked = true;
        WeakReferenceMessenger.Default.Send(new BookmarksChangedMessage());
    }

    public async void HandleHotkeyAction(string action)
    {
        switch (action)
        {
            case "play_pause": await ExecuteWebScript("window.__gv_player.togglePlay()"); break;
            case "fast_forward": await ExecuteWebScript("window.__gv_player.fastForward(10)"); break;
            case "fast_backward": await ExecuteWebScript("window.__gv_player.fastBackward(10)"); break;
            case "volume_up": await ExecuteWebScript("window.__gv_player.volumeUp()"); break;
            case "volume_down": await ExecuteWebScript("window.__gv_player.volumeDown()"); break;
            case "toggle_visibility": IsVisible = !IsVisible; break;
            case "bookmark_page": AddBookmark(); break;
            case "toggle_subtitle": IsSubtitleEnabled = !IsSubtitleEnabled; break;
            case "toggle_minimap": IsMiniMapEnabled = !IsMiniMapEnabled; break;
            case "toggle_minimap_filter": IsMinimapFilterEnabled = !IsMinimapFilterEnabled; break;
            case "opacity_up":
                Opacity = Math.Min(1.0, Opacity + 0.05);
                WeakReferenceMessenger.Default.Send(new OpacityChangedMessage(Opacity));
                break;
            case "opacity_down":
                Opacity = Math.Max(0.1, Opacity - 0.05);
                WeakReferenceMessenger.Default.Send(new OpacityChangedMessage(Opacity));
                break;
        }
    }

    private async Task<string> ExecuteWebScript(string script)
    {
        var tcs = new TaskCompletionSource<string>();
        WeakReferenceMessenger.Default.Send(new ExecuteScriptRequestMessage(script, tcs));
        return await tcs.Task;
    }

    public void InitializeHotkeys()
    {
        _hotkeyService.HotkeyTriggered += HandleHotkeyAction;
        LoadHotkeyBindings();
        _hotkeyService.Start();
    }

    public void ReloadHotkeys()
    {
        LoadHotkeyBindings();
        Log.Information("Hotkeys reloaded from profile");
    }

    /// <summary>
    /// Load hotkey bindings by merging DB overrides with built-in defaults.
    /// Every known action always gets a binding — either from DB or the default.
    /// </summary>
    private void LoadHotkeyBindings()
    {
        var merged = _hotkeyConfigManager.GetMergedBindings();
        _hotkeyService.SetBindings(merged);
    }

    public void InitializeSubtitleSync()
    {
        _subtitleService.DirectionWordDetected += OnDirectionWordDetected;
        _subtitleService.MinimapFilterEnabled = IsMinimapFilterEnabled;
    }

    private void OnDirectionWordDetected(string word)
    {
        WeakReferenceMessenger.Default.Send(new DirectionWordMessage(word));
    }

    public WindowState? LoadWindowState(string name) => _windowStateRepo.Get(name);

    public void SaveWindowState(double x, double y, double w, double h)
    {
        _windowStateRepo.Save(new WindowState
        {
            WindowName = "MainWindow", X = x, Y = y, Width = w, Height = h,
            Opacity = Opacity, IsAlwaysOnTop = true
        });
    }

    public void UpdateBookmarkState(string url) => IsCurrentUrlBookmarked = _bookmarkService.IsUrlBookmarked(url);

    public void Cleanup()
    {
        _hotkeyService.HotkeyTriggered -= HandleHotkeyAction;
        _hotkeyService.Dispose();
        _gameDetector.Dispose();
        _subtitleService.Dispose();
        _tabManager.Cleanup();
    }

    private int? ResolveForegroundGameId()
    {
        return _gameDetector.BookmarkGameConfigId;
    }
}

// ── Messages ──────────────────────────────────────────

public sealed class NavigateToUrlMessage { public string Url { get; } public NavigateToUrlMessage(string u) => Url = u; }
public sealed class WebViewNavigateMessage { public string Url { get; } public WebViewNavigateMessage(string u) => Url = u; }
public sealed class WebViewActionMessage { public WebViewAction Action { get; } public WebViewActionMessage(WebViewAction a) => Action = a; }
public enum WebViewAction { GoBack, GoForward, Refresh }
public sealed class SwitchTabMessage { public TabItem Tab { get; } public SwitchTabMessage(TabItem t) => Tab = t; }
public sealed class TabClosedMessage { public string TabId { get; } public TabClosedMessage(string id) => TabId = id; }
public sealed class BookmarksChangedMessage { }
public sealed class VisibilityChangedMessage { public bool IsVisible { get; } public VisibilityChangedMessage(bool v) => IsVisible = v; }
public sealed class ExecuteScriptRequestMessage { public string Script { get; } public TaskCompletionSource<string> Tcs { get; } public ExecuteScriptRequestMessage(string s, TaskCompletionSource<string> t) { Script = s; Tcs = t; } }
public sealed class DirectionWordMessage { public string Word { get; } public DirectionWordMessage(string w) => Word = w; }
public sealed class HotkeysReloadMessage { }
public sealed class OverlayToggleMessage { public string Type { get; } public bool Enabled { get; } public OverlayToggleMessage(string t, bool e) { Type = t; Enabled = e; } }
public sealed class SubtitleSyncMessage { public bool Start { get; } public SubtitleSyncMessage(bool s) => Start = s; }
public sealed class OpacityChangedMessage { public double Value { get; } public OpacityChangedMessage(double v) => Value = v; }
public sealed class OpenSettingsMessage { }
public sealed class RefreshBookmarksMessage { }
public sealed class SaveWindowStatesMessage { }
public sealed class SeekVideoMessage { public double Seconds { get; } public SeekVideoMessage(double s) => Seconds = s; }
