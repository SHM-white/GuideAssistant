using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Input;
using GuideAssistant.Controls;
using GuideAssistant.Data;
using GuideAssistant.Helpers;
using GuideAssistant.Models;
using GuideAssistant.Services;
using GuideAssistant.Overlays;
using GuideAssistant.ViewModels;
using GuideAssistant.Views;
using H.NotifyIcon;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Serilog;
using System.Text.Json;
using WinRT.Interop;

namespace GuideAssistant;

public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly TabManager _tabManager;
    private readonly WindowManager _windowManager;
    private readonly SubtitleService _subtitleService;
    private readonly DirectionService _directionService;
    private readonly GameDetector _gameDetector;
    private readonly HotkeyService _hotkeyService;
    private readonly HotkeyConfigManager _hotkeyConfigManager;
    private readonly WorkspaceRepository _workspaceRepo;

    private ToolbarWindow? _toolbarWindow;
    private readonly IOverlayController _overlayCtrl;
    private readonly AudioCaptureService _audioCapture;
    private readonly SpeechRecognitionService _speechRecognition;
    private readonly BilibiliApi _bilibiliApi;
    private readonly BookmarkService _bookmarkService;
    private ToolbarViewModel? _toolbarVM;
    private WebView2AudioBridge? _audioBridge;
    private Microsoft.Web.WebView2.Core.CoreWebView2? _webMessageCoreWebView;
    private SettingsWindow? _settingsWindow;
    private TaskbarIcon? _trayIcon;
    private IntPtr _hwnd;
    private System.Timers.Timer? _subtitleTimeSyncTimer;
    private bool _subtitleTimeSyncEnabled;
    private int _bilibiliNavigationVersion;
    private int? _activeWorkspaceGameId;
    private string? _lastTrackedVideoKey;
    private string? _lastTrackedVideoUrl;
    private string? _lastTrackedVideoTitle;
    private double _lastTrackedPosition;
    private double _lastTrackedDuration;
    private DateTime _lastProgressSavedUtc = DateTime.MinValue;
    private bool _videoProgressResumePending;

    public MainViewModel ViewModel => _viewModel;

    public MainWindow(
        MainViewModel viewModel, TabManager tabManager, WindowManager windowManager,
        SubtitleService subtitleService, DirectionService directionService,
        GameDetector gameDetector, HotkeyService hotkeyService, HotkeyConfigManager hotkeyConfigManager,
        IOverlayController overlayCtrl, AudioCaptureService audioCapture, SpeechRecognitionService speechRecognition,
        BilibiliApi bilibiliApi, BookmarkService bookmarkService, WorkspaceRepository workspaceRepo)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _tabManager = tabManager;
        _windowManager = windowManager;
        _subtitleService = subtitleService;
        _directionService = directionService;
        var settings = App.Services.GetRequiredService<SettingsService>();
        var profileId = settings.Get("direction.lexiconProfileId");
        _directionService.ActiveLexiconProfileId = GameDirectionLexicon.FindProfile(profileId) is null ? null : profileId;
        _gameDetector = gameDetector;
        _hotkeyService = hotkeyService;
        _hotkeyConfigManager = hotkeyConfigManager;
        _overlayCtrl = overlayCtrl;
        _audioCapture = audioCapture;
        _speechRecognition = speechRecognition;
        _bilibiliApi = bilibiliApi;
        _bookmarkService = bookmarkService;
        _workspaceRepo = workspaceRepo;

        // React to hotkey binding changes (from Settings or elsewhere)
        _hotkeyConfigManager.BindingsChanged += () =>
        {
            _viewModel.ReloadHotkeys();
        };

        _hwnd = WindowNative.GetWindowHandle(this);
        _windowManager.MainWindowHandle = _hwnd;
        RootGrid.DataContext = _viewModel;

        Closed += MainWindow_Closed;

        InitializeWindow();
        InitializeWebView();
        _viewModel.InitializeHotkeys();
        _viewModel.InitializeSubtitleSync();
        RestoreWindowState();
        // Foreground detection is polled on a background thread; the hotkey
        // profile switch belongs on the UI thread with the keyboard hook.
        _gameDetector.ForegroundGameChanged += OnForegroundGameChanged;
        _gameDetector.Start();

        RegisterMessengerHandlers();
        _subtitleTimeSyncEnabled = _viewModel.IsSubtitleEnabled;
        if (_subtitleTimeSyncEnabled) _overlayCtrl.ShowSubtitle();
        StartSubtitleTimeSync();
        if (_viewModel.IsMiniMapEnabled) _overlayCtrl.ShowMiniMap();
        RootGrid.Loaded += async (_, _) =>
        {
            var notice = App.Services.GetRequiredService<DataBackupService>().StartupNotice;
            if (notice == null) return;
            await new Microsoft.UI.Xaml.Controls.ContentDialog
            {
                Title = "数据与备份", Content = notice, CloseButtonText = "知道了",
                XamlRoot = RootGrid.XamlRoot
            }.ShowAsync();
        };
        InitializeTrayIcon();

        try
        {
            _toolbarWindow = App.Services.GetRequiredService<ToolbarWindow>();
            _toolbarWindow.Activate();
            ConnectToolbarViewModel();
        }
        catch (Exception ex) { Log.Error(ex, "Failed to create ToolbarWindow"); }
    }

    private void OnForegroundGameChanged(GameConfig? game)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _hotkeyConfigManager.SetActiveGame(game?.Id);

            if (game != null && _activeWorkspaceGameId != game.Id)
            {
                if (_activeWorkspaceGameId.HasValue)
                    SaveGameWorkspace(_activeWorkspaceGameId.Value);

                _activeWorkspaceGameId = game.Id;
                RestoreGameWorkspace(game.Id);
            }
        });
    }

    private void InitializeWindow()
    {
        var titleBar = AppWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveForegroundColor = Colors.Transparent;
        AppWindow.Title = "";
        titleBar.SetDragRectangles(new Windows.Graphics.RectInt32[]
        {
            new Windows.Graphics.RectInt32 { X = 0, Y = 0, Width = 100000, Height = 48 }
        });
        var presenter = AppWindow.Presenter as OverlappedPresenter;
        if (presenter != null) presenter.IsAlwaysOnTop = true;
        AppWindow.Show();
        Log.Information("MainWindow initialized");
    }

    private void RestoreToolsBtn_Click(object sender, RoutedEventArgs e)
    {
        ShowToolbarWindow();

        if (_viewModel.IsSubtitleEnabled && !_overlayCtrl.IsSubtitleVisible)
        {
            _overlayCtrl.ShowSubtitle();
            _subtitleTimeSyncEnabled = true;
        }
        if (_viewModel.IsMiniMapEnabled && !_overlayCtrl.IsMiniMapVisible)
        {
            _overlayCtrl.ShowMiniMap();
        }
    }

    private void ShowToolbarWindow()
    {
        try
        {
            if (_toolbarWindow is null)
            {
                _toolbarWindow = App.Services.GetRequiredService<ToolbarWindow>();
                _toolbarWindow.Closed += (s, e) => _toolbarWindow = null;
                _toolbarWindow.Activate();
                ConnectToolbarViewModel();
            }
            else
            {
                _toolbarWindow.AppWindow.Show();
            }
        }
        catch (Exception ex) { Log.Error(ex, "Failed to show ToolbarWindow"); }
    }

    private void InitializeWebView()
    {
        WebViewControl.Initialize(_tabManager);
        WebViewControl.TitleChanged += title => _viewModel.CurrentTitle = title;
        WebViewControl.UrlChanged += url =>
        {
            var navigationVersion = System.Threading.Interlocked.Increment(ref _bilibiliNavigationVersion);
            PersistCurrentVideoProgress(force: true);
            _videoProgressResumePending = false;
            if (VideoProgressPolicy.TryBuildVideoKey(url, out var newKey))
            {
                _lastTrackedVideoKey = newKey;
                _lastTrackedVideoUrl = url;
                _lastTrackedVideoTitle = _viewModel.CurrentTitle;
                _lastTrackedPosition = 0;
                _lastTrackedDuration = 0;
                _videoProgressResumePending = !VideoProgressPolicy.HasExplicitTimestamp(url);
            }
            else
            {
                _lastTrackedVideoKey = null;
            }

            _viewModel.CurrentUrl = url;
            _viewModel.UpdateBookmarkState(url);

            // Update toolbar address bar for every navigation
            _toolbarVM?.OnUrlChanged(url);

            if (_lastTrackedVideoKey != null || BilibiliMomentLink.IsVideoUrl(url))
            {
                _ = HandleBilibiliVideoNavigationAsync(url, navigationVersion);
            }
            else
            {
                if (_webMessageCoreWebView != null)
                {
                    _webMessageCoreWebView.WebMessageReceived -= OnWebMessageReceived;
                    _webMessageCoreWebView = null;
                }
                _audioBridge?.Dispose();
                _audioBridge = null;
                _subtitleService.SetCoreWebView(null);
                _ = _subtitleService.StopSessionAsync();
            }
        };
        WebViewControl.LoadingStateChanged += isLoading => _viewModel.IsLoading = isLoading;
        _subtitleService.SubtitleChanged += text =>
        {
            Log.Information("MainWindow subtitle received: \"{Text}\" (overlay visible={Vis})", text, _overlayCtrl.IsSubtitleVisible);
            DispatcherQueue.TryEnqueue(() => _overlayCtrl.UpdateSubtitle(text));
        };
        if (_tabManager.ActiveTab != null) LoadTab(_tabManager.ActiveTab);
    }

    private void LoadTab(TabItem tab) => WebViewControl.LoadUrl(tab, tab.Url);

    private async Task HandleBilibiliVideoNavigationAsync(string url, int navigationVersion)
    {
        var bvid = BilibiliApi.ExtractBvid(url);
        Log.Information("MainWindow: B站 video detected, url={Url} bvid={Bvid}", url, bvid);

        var wv = WebViewControl.CurrentCoreWebView2;
        _audioBridge?.Dispose();
        _audioBridge = null;

        if (wv != null)
        {
            var bridge = new WebView2AudioBridge(wv, _audioCapture);
            _audioBridge = bridge;

            try
            {
                await bridge.InitializeAsync();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "MainWindow: WebView2 audio bridge initialization failed");
            }

            if (navigationVersion != System.Threading.Volatile.Read(ref _bilibiliNavigationVersion) || !ReferenceEquals(_audioBridge, bridge) || !ReferenceEquals(WebViewControl.CurrentCoreWebView2, wv))
            {
                bridge.Dispose();
                return;
            }

            // Extract B站 cookies for API authentication
            _ = ExtractBilibiliCookiesAsync(wv);

            AttachWebMessageHandler(wv);
        }

        if (navigationVersion != System.Threading.Volatile.Read(ref _bilibiliNavigationVersion))
        {
            return;
        }

        _subtitleService.SetCoreWebView(wv);
        await _subtitleService.LoadSubtitle(url);

        if (navigationVersion != System.Threading.Volatile.Read(ref _bilibiliNavigationVersion))
            return;

        if (VideoProgressPolicy.TryBuildVideoKey(url, out var key))
        {
            var saved = _workspaceRepo.GetVideoProgress(key);
            if (saved != null && VideoProgressPolicy.ShouldAutoResume(saved.PositionSeconds, saved.DurationSeconds, url))
            {
                _ = TryResumeVideoProgressAsync(saved.PositionSeconds, navigationVersion);
                return;
            }
        }

        _videoProgressResumePending = false;
    }

    private async Task TryResumeVideoProgressAsync(double targetSeconds, int navigationVersion)
    {
        try
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (navigationVersion != System.Threading.Volatile.Read(ref _bilibiliNavigationVersion))
                    return;

                var json = await WebViewControl.ExecuteScript("window.__gv_player?.getTime() ?? null");
                if (navigationVersion != System.Threading.Volatile.Read(ref _bilibiliNavigationVersion))
                    return;

                if (!string.IsNullOrEmpty(json) && !_viewModel.IsLoading)
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object &&
                        root.TryGetProperty("duration", out var duration) && duration.ValueKind == JsonValueKind.Number &&
                        duration.TryGetDouble(out var seconds) && double.IsFinite(seconds) && seconds > 0 &&
                        targetSeconds < seconds - 10)
                    {
                        await WebViewControl.SeekVideoAsync(targetSeconds);
                        return;
                    }
                }

                if (attempt < 5) await Task.Delay(500);
            }
        }
        finally
        {
            if (navigationVersion == System.Threading.Volatile.Read(ref _bilibiliNavigationVersion))
                _videoProgressResumePending = false;
        }
    }

    private void AttachWebMessageHandler(Microsoft.Web.WebView2.Core.CoreWebView2 wv)
    {
        if (_webMessageCoreWebView != null)
        {
            _webMessageCoreWebView.WebMessageReceived -= OnWebMessageReceived;
        }

        wv.WebMessageReceived -= OnWebMessageReceived;
        wv.WebMessageReceived += OnWebMessageReceived;
        _webMessageCoreWebView = wv;
    }

    private void OnWebMessageReceived(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs msg)
    {
        var txt = msg.TryGetWebMessageAsString();
        if (string.IsNullOrEmpty(txt)) return;
        if (txt.StartsWith("__gv_debug:"))
        {
            Log.Information("[WebView] {Msg}", txt);
        }
        else if (txt.StartsWith("__gv_subtitle_json:"))
        {
            var payload = txt["__gv_subtitle_json:".Length..];
            var sep = payload.IndexOf(':');
            if (sep > 0)
            {
                var header = payload[..sep];
                var json = payload[(sep + 1)..];
                var bvid = header;
                var page = 1;
                var pSep = header.IndexOf("|p=", StringComparison.Ordinal);
                if (pSep > 0)
                {
                    bvid = header[..pSep];
                    if (!int.TryParse(header[(pSep + 3)..], out page) || page < 1)
                        page = 1;
                }
                BilibiliApi.CacheInterceptedSubtitle(bvid, json, page);
                _ = _subtitleService.ReplaceWithInterceptedAsync(bvid, json, page);
            }
        }
    }

    // ── Messenger Handlers ──────────────────────────────

    private void RegisterMessengerHandlers()
    {
        WeakReferenceMessenger.Default.Register<SaveWindowStatesMessage>(this, (_, _) => SaveWindowState());
        WeakReferenceMessenger.Default.Register<SeekVideoMessage>(this, (r, m) => _ = WebViewControl.SeekVideoAsync(m.Seconds));
        WeakReferenceMessenger.Default.Register<WebViewNavigateMessage>(this, (r, m) =>
            WebViewControl.Navigate(m.Url));

        WeakReferenceMessenger.Default.Register<WebViewActionMessage>(this, (r, m) =>
        {
            switch (m.Action)
            {
                case WebViewAction.GoBack: WebViewControl.GoBack(); break;
                case WebViewAction.GoForward: WebViewControl.GoForward(); break;
                case WebViewAction.Refresh: WebViewControl.Refresh(); break;
            }
        });

        WeakReferenceMessenger.Default.Register<SwitchTabMessage>(this, (r, m) => LoadTab(m.Tab));
        WeakReferenceMessenger.Default.Register<TabClosedMessage>(this, (r, m) => WebViewControl.RemoveWebView(m.TabId));

        WeakReferenceMessenger.Default.Register<VisibilityChangedMessage>(this, (r, m) =>
        {
            if (m.IsVisible)
                Win32Helper.ShowWindow(_hwnd, Win32Helper.SW_SHOW);
            else
                Win32Helper.ShowWindow(_hwnd, Win32Helper.SW_HIDE);
        });

        WeakReferenceMessenger.Default.Register<ExecuteScriptRequestMessage>(this, async (r, m) =>
        {
            var result = await WebViewControl.ExecuteScript(m.Script);
            m.Tcs.SetResult(result);
        });

        WeakReferenceMessenger.Default.Register<OpacityChangedMessage>(this, (r, m) =>
            _windowManager.SetOpacity(_hwnd, m.Value));

        WeakReferenceMessenger.Default.Register<OverlayToggleMessage>(this, (r, m) =>
        {
            if (m.Type == "subtitle")
            {
                _subtitleTimeSyncEnabled = m.Enabled;
                if (m.Enabled) _overlayCtrl.ShowSubtitle();
                else _overlayCtrl.HideSubtitle();
            }
            else if (m.Type == "minimap")
            {
                if (m.Enabled) { _overlayCtrl.ShowMiniMap(); }
                else { _overlayCtrl.HideMiniMap(); }
            }
        });

        WeakReferenceMessenger.Default.Register<DirectionWordMessage>(this, (r, m) =>
        {
            _overlayCtrl.ShowDirection(m.Word);
        });

        WeakReferenceMessenger.Default.Register<SubtitleSyncMessage>(this, (r, m) =>
        {
            _subtitleTimeSyncEnabled = m.Start;
            if (!m.Start) _overlayCtrl.UpdateSubtitle("");
        });

        WeakReferenceMessenger.Default.Register<OpenSettingsMessage>(this, (r, m) =>
            OpenSettingsWindow());
    }

    private void ConnectToolbarViewModel()
    {
        _toolbarVM = App.Services.GetRequiredService<ToolbarViewModel>();
        _toolbarVM.NavigateToUrlRequested += url =>
        {
            if (_tabManager.ActiveTab != null)
            {
                // Navigate once; duplicate CoreWebView2.Navigate calls reset playback.
                _tabManager.ActiveTab.Url = url;
                WebViewControl.Navigate(url);
            }
        };
        _toolbarVM.WebViewActionRequested += action =>
        {
            switch (action)
            {
                case WebViewAction.GoBack: WebViewControl.GoBack(); break;
                case WebViewAction.GoForward: WebViewControl.GoForward(); break;
                case WebViewAction.Refresh: WebViewControl.Refresh(); break;
            }
        };
        _toolbarVM.CloseTabRequested += tabId => WebViewControl.RemoveWebView(tabId);
        _toolbarVM.TabSwitched += tab => LoadTab(tab);
        _toolbarVM.SettingsRequested += OpenSettingsWindow;
        _toolbarVM.SaveVideoMomentRequested += SaveVideoMomentAsync;
        _toolbarVM.CopyVideoMomentRequested += CopyVideoMomentAsync;
    }

    private async Task<string> SaveVideoMomentAsync()
    {
        try
        {
            var (moment, error) = await TryCaptureVideoMomentAsync();
            if (moment is not { } captured)
                return error;

            var (markedUrl, timeLabel, pageTitle) = captured;
            if (_bookmarkService.IsUrlBookmarked(markedUrl))
                return "该时间点已经收藏";

            var title = string.IsNullOrWhiteSpace(pageTitle) || pageTitle == "新标签页"
                ? "B站攻略" : pageTitle;
            _bookmarkService.QuickAdd($"{title} [{timeLabel}]", markedUrl, tags: "视频时间点",
                gameConfigId: _gameDetector.BookmarkGameConfigId);
            return $"已收藏 {timeLabel}，从右侧收藏夹点击跳转";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to save Bilibili playback position");
            return "无法保存当前播放时间，请重试";
        }
    }

    private async Task<string> CopyVideoMomentAsync()
    {
        try
        {
            var (moment, error) = await TryCaptureVideoMomentAsync();
            if (moment is not { } captured)
                return error;

            var (markedUrl, timeLabel, _) = captured;
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(markedUrl);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            return $"已复制时刻链接 {timeLabel}";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to copy Bilibili playback position");
            return "无法复制当前时刻链接，请重试";
        }
    }

    private async Task<((string MarkedUrl, string TimeLabel, string? Title)? Moment, string Error)>
        TryCaptureVideoMomentAsync()
    {
        var active = _tabManager.ActiveTab;
        if (active == null || !BilibiliMomentLink.IsVideoUrl(active.Url))
            return (null, "请先打开 B 站视频，再记录播放时间");

        var json = await WebViewControl.ExecuteScript("window.__gv_player?.getTime() ?? null");
        if (!ReferenceEquals(active, _tabManager.ActiveTab))
            return (null, "标签页已切换，请重试");
        if (string.IsNullOrWhiteSpace(json))
            return (null, "播放器尚未加载完成");

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("current", out var current) ||
            current.ValueKind != System.Text.Json.JsonValueKind.Number ||
            !current.TryGetDouble(out var seconds) ||
            !BilibiliMomentLink.TryCreate(active.Url, seconds, out var markedUrl, out var second))
            return (null, "无法读取有效的播放时间");

        return ((markedUrl, BilibiliMomentLink.FormatTime(second), active.Title), string.Empty);
    }

    private void OpenSettingsWindow()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        var settingsVm = App.Services.GetRequiredService<SettingsViewModel>();
        settingsVm.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.IsSubtitleEnabled))
                _viewModel.IsSubtitleEnabled = settingsVm.IsSubtitleEnabled;
            else if (e.PropertyName == nameof(SettingsViewModel.IsMiniMapEnabled))
                _viewModel.IsMiniMapEnabled = settingsVm.IsMiniMapEnabled;
            else if (e.PropertyName == nameof(SettingsViewModel.IsMinimapFilterEnabled))
                _viewModel.IsMinimapFilterEnabled = settingsVm.IsMinimapFilterEnabled;
            else if (e.PropertyName == nameof(SettingsViewModel.Opacity))
            {
                // Persist the same value we render; otherwise it reverts on restart.
                _viewModel.Opacity = settingsVm.Opacity;
                WeakReferenceMessenger.Default.Send(new OpacityChangedMessage(settingsVm.Opacity));
            }
        };
        _settingsWindow = new SettingsWindow(settingsVm);
        _settingsWindow.Closed += (s, e) => _settingsWindow = null;
        _settingsWindow.Activate();
    }

    // ── Subtitle Time Sync ──────────────────────────────

    private void StartSubtitleTimeSync()
    {
        _subtitleTimeSyncTimer?.Dispose();
        _subtitleTimeSyncTimer = new System.Timers.Timer(500) { AutoReset = true };
        _subtitleTimeSyncTimer.Elapsed += (s, e) =>
        {
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (_subtitleTimeSyncTimer == null || (!_subtitleTimeSyncEnabled && _lastTrackedVideoKey == null) || _viewModel.IsLoading)
                    return;

                try
                {
                    var navigationVersion = System.Threading.Volatile.Read(ref _bilibiliNavigationVersion);
                    var json = await WebViewControl.ExecuteScript("window.__gv_player?.getTime() ?? null");
                    if (navigationVersion != System.Threading.Volatile.Read(ref _bilibiliNavigationVersion) ||
                        string.IsNullOrEmpty(json) || _viewModel.IsLoading)
                        return;

                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object ||
                        !root.TryGetProperty("current", out var current) || current.ValueKind != JsonValueKind.Number ||
                        !current.TryGetDouble(out var position))
                        return;

                    if (_subtitleTimeSyncEnabled) _subtitleService.UpdateTime(position);

                    if (_lastTrackedVideoKey != null)
                    {
                        _lastTrackedPosition = position;
                        if (root.TryGetProperty("duration", out var duration) && duration.ValueKind == JsonValueKind.Number &&
                            duration.TryGetDouble(out var dur))
                            _lastTrackedDuration = dur;
                        _lastTrackedVideoTitle = _viewModel.CurrentTitle;

                        // Let the resume lookup read the saved position before the next periodic write.
                        if (!_videoProgressResumePending && (DateTime.UtcNow - _lastProgressSavedUtc).TotalSeconds >= 5)
                            PersistCurrentVideoProgress(force: false);
                    }
                }
                catch (Exception ex) { Log.Debug(ex, "Subtitle sync tick failed"); }
            });
        };
        _subtitleTimeSyncTimer.Start();
    }

    private void StopSubtitleTimeSync() { _subtitleTimeSyncTimer?.Dispose(); _subtitleTimeSyncTimer = null; }

    private void PersistCurrentVideoProgress(bool force)
    {
        if (_lastTrackedVideoKey == null || string.IsNullOrEmpty(_lastTrackedVideoUrl)) return;

        var now = DateTime.UtcNow;
        if (!force && (now - _lastProgressSavedUtc).TotalSeconds < 5) return;

        if (VideoProgressPolicy.ShouldClearCompleted(_lastTrackedPosition, _lastTrackedDuration))
        {
            _workspaceRepo.DeleteVideoProgress(_lastTrackedVideoKey);
            _lastProgressSavedUtc = now;
            return;
        }

        if (VideoProgressPolicy.ShouldPersistProgress(_lastTrackedPosition, _lastTrackedDuration))
        {
            _workspaceRepo.UpsertVideoProgress(new VideoProgressRecord
            {
                VideoKey = _lastTrackedVideoKey,
                Url = _lastTrackedVideoUrl,
                Title = _lastTrackedVideoTitle,
                PositionSeconds = _lastTrackedPosition,
                DurationSeconds = _lastTrackedDuration,
                UpdatedAt = now.ToString("O")
            });
            _lastProgressSavedUtc = now;
        }
    }

    // ── Tray Icon ──────────────────────────────────────

    private void InitializeTrayIcon()
    {
        _trayIcon = new TaskbarIcon
        {
            ToolTipText = "GuideAssistant",
            IconSource = new GeneratedIconSource
            {
                Text = "GA",
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI"),
                FontSize = 28,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Colors.White),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Windows.UI.Color.FromArgb(0xFF, 0x33, 0x88, 0xCC))
            },
            LeftClickCommand = new RelayCommand(() => ShowToolbarWindow()),
            RightClickCommand = new RelayCommand(() =>
            {
                var result = Win32Helper.ShowPopupMenu(_hwnd, new string?[] { "打开工具窗口", "打开设置", null, "退出应用" });
                switch (result)
                {
                    case 1:
                        ShowToolbarWindow();
                        break;
                    case 2:
                        OpenSettingsWindow();
                        break;
                    case 4:
                        Close();
                        break;
                }
            })
        };

        RootGrid.Children.Add(_trayIcon);
    }

    // ── Window State ────────────────────────────────────

    private void RestoreWindowState()
    {
        var state = _viewModel.LoadWindowState("MainWindow");
        if (state == null || AppWindow == null) return;
        try
        {
            var bounds = _windowManager.ClampToVisibleMonitors((int)state.X, (int)state.Y, (int)state.Width, (int)state.Height);
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
            _windowManager.SetOpacity(_hwnd, _viewModel.Opacity);
        }
        catch (Exception ex) { Log.Warning(ex, "Restore window state failed"); }
    }

    private void SaveWindowState()
    {
        var pos = AppWindow.Position;
        var size = AppWindow.Size;
        _viewModel.SaveWindowState(pos.X, pos.Y, size.Width, size.Height);
    }

    private void SaveGameWorkspace(int gameConfigId)
    {
        var mainPosition = AppWindow.Position;
        var mainSize = AppWindow.Size;
        var toolbarPosition = _toolbarWindow?.AppWindow.Position;
        var toolbarSize = _toolbarWindow?.AppWindow.Size;

        _workspaceRepo.UpsertGameWorkspace(new GameWorkspaceRecord
        {
            GameConfigId = gameConfigId,
            MainX = mainPosition.X,
            MainY = mainPosition.Y,
            MainWidth = mainSize.Width,
            MainHeight = mainSize.Height,
            Opacity = _viewModel.Opacity,
            ToolbarX = toolbarPosition?.X,
            ToolbarY = toolbarPosition?.Y,
            ToolbarWidth = toolbarSize?.Width,
            ToolbarHeight = toolbarSize?.Height,
            LastUrl = _tabManager.ActiveTab?.Url,
            UpdatedAt = DateTime.UtcNow.ToString("O")
        });
    }

    private void RestoreGameWorkspace(int gameConfigId)
    {
        var ws = _workspaceRepo.GetGameWorkspace(gameConfigId);
        if (ws == null) return;

        if (ws is { MainWidth: >= 320, MainHeight: >= 200 })
        {
            var position = AppWindow.Position;
            var bounds = _windowManager.ClampToVisibleMonitors((int)(ws.MainX ?? position.X),
                (int)(ws.MainY ?? position.Y), (int)ws.MainWidth.Value, (int)ws.MainHeight.Value);
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
        }

        if (ws.Opacity is >= 0.1 and <= 1.0)
        {
            _viewModel.Opacity = ws.Opacity.Value;
            _windowManager.SetOpacity(_hwnd, ws.Opacity.Value);
        }

        if (_toolbarWindow != null && ws is { ToolbarWidth: >= 320, ToolbarHeight: >= 200, ToolbarX: double x, ToolbarY: double y })
            _toolbarWindow.ApplyWorkspaceBounds((int)x, (int)y, (int)ws.ToolbarWidth.Value, (int)ws.ToolbarHeight.Value);

        if (_tabManager.ActiveTab is { } activeTab &&
            Uri.TryCreate(ws.LastUrl, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
            !string.Equals(ws.LastUrl, _viewModel.CurrentUrl, StringComparison.OrdinalIgnoreCase))
        {
            activeTab.Url = uri.OriginalString;
            WebViewControl.Navigate(activeTab.Url);
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        SaveWindowState();
        PersistCurrentVideoProgress(force: true);
        if (_activeWorkspaceGameId.HasValue)
            SaveGameWorkspace(_activeWorkspaceGameId.Value);

        System.Threading.Interlocked.Increment(ref _bilibiliNavigationVersion);
        StopSubtitleTimeSync();
        _overlayCtrl.HideSubtitle();
        _overlayCtrl.HideMiniMap();
        _overlayCtrl.Dispose();
        _toolbarWindow?.CloseForReal();
        _settingsWindow?.Close();
        _viewModel.Cleanup();
        _gameDetector.ForegroundGameChanged -= OnForegroundGameChanged;
        _gameDetector.Dispose();
        _speechRecognition.StopAsync().GetAwaiter().GetResult();
        _speechRecognition.Dispose();
        _audioBridge?.Dispose();
        Log.Information("Application shutting down");
    }

    private async Task ExtractBilibiliCookiesAsync(Microsoft.Web.WebView2.Core.CoreWebView2 wv)
    {
        try
        {
            var cookieManager = wv.CookieManager;
            var cookies = await cookieManager.GetCookiesAsync("https://bilibili.com");
            var names = new[] { "SESSDATA", "bili_jct", "DedeUserID", "DedeUserID__ckMd5", "buvid3", "buvid4" };
            var parts = new List<string>();
            foreach (var c in cookies)
            {
                if (names.Contains(c.Name))
                    parts.Add($"{c.Name}={c.Value}");
            }
            _bilibiliApi.SetCookies(string.Join("; ", parts));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to extract B站 cookies");
        }
    }
}
