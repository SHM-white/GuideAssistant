using GuideAssistant.Models;
using GuideAssistant.Data;
using GuideAssistant.Helpers;
using GuideAssistant.Services;
using GuideAssistant.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Windows.Graphics;

namespace GuideAssistant.Views;

public sealed partial class ToolbarWindow : Window
{
    private readonly ToolbarViewModel _viewModel;
    private readonly TabManager _tabManager;
    private readonly BookmarkService _bookmarkService;
    private readonly GameDetector _gameDetector;
    private readonly GameGuideResumeRepository _guideResumes;
    private readonly PreferenceRepository _preferences;
    private const string PlacementKey = "toolbar.window_placement";
    private const string BookmarkGroupingKey = "toolbar.bookmark_grouping";
    private const string PinnedGameKey = "toolbar.pinned_guide_game";
    private IReadOnlyList<GuideGameOption> _pinnedGameOptions = Array.Empty<GuideGameOption>();
    private int? _pinnedGameId;
    private bool _updatingPinnedGamePicker;
    private string BookmarkGroupingMode => (BookmarkGrouping.SelectedItem as ComboBoxItem)?.Tag as string ?? "game";
    private readonly DispatcherQueueTimer _guideAutosaveTimer;
    private GuideAutosaveSession? _guideAutosave;
    private bool _guideAutosavePending;
    private bool _savingGuideResume;
    private bool _suppressSelectionChanged;
    private bool _allowClose;
    private RectInt32? _lastNormalPlacement;
    private string? _persistedPlacement;

    public void CloseForReal()
    {
        PersistPlacement();
        _allowClose = true;
        Close();
    }

    private ObservableCollection<BookmarkTreeNode>? _bookmarkRootNodes;

    public ToolbarWindow(
        ToolbarViewModel viewModel,
        TabManager tabManager,
        BookmarkService bookmarkService,
        GameDetector gameDetector,
        GameGuideResumeRepository guideResumes,
        PreferenceRepository preferences)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _tabManager = tabManager;
        _bookmarkService = bookmarkService;
        _gameDetector = gameDetector;
        _guideResumes = guideResumes;
        _preferences = preferences;
        _guideAutosaveTimer = DispatcherQueue.CreateTimer();
        _guideAutosaveTimer.Interval = TimeSpan.FromSeconds(15);
        _guideAutosaveTimer.IsRepeating = true;
        _guideAutosaveTimer.Tick += AutoGuideResume_Tick;

        InitializeWindow();
        InitializeTabList();
        InitializeNavBar();
        InitializeBookmarksPanel();
        WireViewModelEvents();
        _gameDetector.GuideGameChanged += OnGuideGameChanged;
        Closed += (_, _) =>
        {
            _gameDetector.GuideGameChanged -= OnGuideGameChanged;
            StopGuideAutosave();
            _guideAutosaveTimer.Tick -= AutoGuideResume_Tick;
            BookmarkGrouping.SelectionChanged -= BookmarkGrouping_SelectionChanged;
        };
        // Detection can already have completed before the toolbar was created.
        OnGuideGameChanged();
    }

    private void InitializeWindow()
    {
        var titleBar = AppWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        titleBar.ButtonInactiveBackgroundColor = Windows.UI.Color.FromArgb(0, 0, 0, 0);
        AppWindow.Resize(new SizeInt32 { Width = 800, Height = 320 });
        RestoreToolbarPlacement();
        AppWindow.Changed += ToolbarAppWindow_Changed;
        var presenter = AppWindow.Presenter as OverlappedPresenter;
        if (presenter != null) presenter.IsAlwaysOnTop = true;

        AppWindow.Closing += (sender, args) =>
        {
            if (_allowClose) return;
            args.Cancel = true;
            PersistPlacement();
            AppWindow.Hide();
            Log.Information("ToolbarWindow hidden to tray");
        };

        Closed += (_, _) =>
        {
            AppWindow.Changed -= ToolbarAppWindow_Changed;
            Log.Information("ToolbarWindow closed");
        };
        Log.Information("ToolbarWindow initialized");
    }

    private void RestoreToolbarPlacement()
    {
        try
        {
            _persistedPlacement = _preferences.Read(PlacementKey);
            if (WindowPlacement.Parse(_persistedPlacement) is { } saved)
                AppWindow.MoveAndResize(WindowPlacement.FitToDisplay(saved));
        }
        catch (Exception ex) { Log.Warning(ex, "Could not restore the toolbar position"); }
        _lastNormalPlacement = WindowPlacement.Capture(AppWindow);
    }

    private void ToolbarAppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_allowClose && (args.DidPositionChange || args.DidSizeChange) &&
            sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
            _lastNormalPlacement = WindowPlacement.Capture(sender);
    }

    internal void PersistPlacement()
    {
        try
        {
            if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored }
                && AppWindow.IsVisible)
                _lastNormalPlacement = WindowPlacement.Capture(AppWindow);
            if (_lastNormalPlacement is not { } current || current.Width <= 0 || current.Height <= 0) return;
            var value = WindowPlacement.Serialize(current);
            if (value == _persistedPlacement) return;
            _preferences.Save(PlacementKey, value);
            _persistedPlacement = value;
        }
        catch (Exception ex) { Log.Warning(ex, "Could not save the toolbar position"); }
    }

    internal void ShowToolbar(bool resetPlacement = false)
    {
        AppWindow.Show();
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        if (presenter.State == OverlappedPresenterState.Minimized || (resetPlacement && presenter.State != OverlappedPresenterState.Restored))
            presenter.Restore();
        if (presenter.State != OverlappedPresenterState.Restored) return;

        var current = WindowPlacement.Capture(AppWindow);
        var desired = resetPlacement ? new RectInt32 { Width = 800, Height = 320 } : current;
        var visible = WindowPlacement.FitToDisplay(desired, centerOnPrimary: resetPlacement);
        if (visible.X != current.X || visible.Y != current.Y ||
            visible.Width != current.Width || visible.Height != current.Height)
            AppWindow.MoveAndResize(visible);
        if (resetPlacement) PersistPlacement();
    }

    private void WireViewModelEvents()
    {
        _viewModel.NavigateToUrlRequested += url =>
        {
            NavBarControl.SetUrl(url);
            // Forward to MainViewModel via its NavigateToUrlCommand (accessed via DI)
        };

        _viewModel.BookmarkChanged += RefreshBookmarksPanel;
        _viewModel.BookmarksRefreshRequested += RefreshBookmarksPanel;

        _bookmarkService.BookmarksChanged += () =>
            DispatcherQueue.TryEnqueue(RefreshBookmarksPanel);
    }

    // ── Tab List ─────────────────────────────────────────

    private void InitializeTabList()
    {
        _tabManager.Tabs.CollectionChanged += (s, e) =>
        {
            if (_guideAutosave is { } session && !_tabManager.Tabs.Contains(session.Tab))
                StopGuideAutosaveAfterNavigation();
            TabListView.ItemsSource = null;
            TabListView.ItemsSource = _tabManager.Tabs;
            SelectActiveTab();
        };
        _tabManager.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(TabManager.ActiveTab))
                SelectActiveTab();
        };
        TabListView.ItemsSource = _tabManager.Tabs;
        SelectActiveTab();
    }

    private void SelectActiveTab()
    {
        if (_tabManager.ActiveTab != null)
        {
            _suppressSelectionChanged = true;
            TabListView.SelectedItem = _tabManager.ActiveTab;
            _suppressSelectionChanged = false;
        }
    }

    private void TabListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelectionChanged) return;
        if (TabListView.SelectedItem is TabItem tab)
            _viewModel.SelectTabCommand.Execute(tab);
    }

    private void TabFavoriteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is TabItem tab)
            _viewModel.QuickBookmarkTabCommand.Execute(tab);
    }

    private void TabCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is TabItem tab)
            _viewModel.CloseTabItemCommand.Execute(tab);
    }

    private void NewTabBtn_Click(object sender, RoutedEventArgs e)
        => _viewModel.AddNewTabCommand.Execute(null);

    private async void SaveVideoMomentBtn_Click(object sender, RoutedEventArgs e)
    {
        SaveMomentButton.IsEnabled = false;
        try
        {
            MomentStatusText.Text = await _viewModel.SaveVideoMomentAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Video moment save failed");
            MomentStatusText.Text = "保存失败，请检查日志";
        }
        finally
        {
            SaveMomentButton.IsEnabled = true;
        }
    }

    // ── Navigation Bar ───────────────────────────────────

    private void InitializeNavBar()
    {
        NavBarControl.NavigateRequested += url => _viewModel.NavigateCommand.Execute(url);
        NavBarControl.BackRequested += () => _viewModel.NavigateBackCommand.Execute(null);
        NavBarControl.ForwardRequested += () => _viewModel.NavigateForwardCommand.Execute(null);
        NavBarControl.RefreshRequested += () => _viewModel.NavigateRefreshCommand.Execute(null);
        NavBarControl.BookmarkRequested += () => _viewModel.BookmarkCurrentPageCommand.Execute(null);
        NavBarControl.SettingsRequested += () => _viewModel.OpenSettingsCommand.Execute(null);

        _viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(ToolbarViewModel.UrlBarText))
            {
                NavBarControl.SetUrl(_viewModel.UrlBarText);
                NavBarControl.SetBookmarkState(_viewModel.IsCurrentBookmarked);
            }
            else if (e.PropertyName == nameof(ToolbarViewModel.IsCurrentBookmarked))
                NavBarControl.SetBookmarkState(_viewModel.IsCurrentBookmarked);
        };

        if (_tabManager.ActiveTab != null)
        {
            NavBarControl.SetUrl(_tabManager.ActiveTab.Url);
            NavBarControl.SetBookmarkState(_bookmarkService.IsUrlBookmarked(_tabManager.ActiveTab.Url));
        }
    }

    // ── Bookmarks Panel ──────────────────────────────────

    private void InitializeBookmarksPanel()
    {
        try
        {
            var saved = _preferences.Read(BookmarkGroupingKey);
            if (int.TryParse(_preferences.Read(PinnedGameKey), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                _pinnedGameId = id;
            var item = BookmarkGrouping.Items.OfType<ComboBoxItem>().FirstOrDefault(x => x.Tag as string == saved);
            if (item is not null) BookmarkGrouping.SelectedItem = item;
        }
        catch (Exception ex) { Log.Warning(ex, "Could not restore the bookmark grouping"); }

        // Attach after restoring the selection so startup does not write it back.
        BookmarkGrouping.SelectionChanged += BookmarkGrouping_SelectionChanged;
        RefreshBookmarksPanel();
    }

    private void OnGuideGameChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_allowClose && BookmarkGroupingMode == "follow-game") RefreshBookmarksPanel();
        });
    }

    private sealed record GuideGameOption(int Id, string Name);
    private GuideGameOption? SelectedPinnedGame => (PinnedGamePicker.SelectedItem as ComboBoxItem)?.Tag as GuideGameOption;

    private GuideGameOption? GetGuideGame() => BookmarkGroupingMode switch
    {
        "follow-game" when _gameDetector.CurrentGuideGame is { } game => new(game.Id, game.GameName),
        "pinned-game" => SelectedPinnedGame,
        _ => null
    };

    private void RefreshPinnedGamePicker()
    {
        var pinnedMode = BookmarkGroupingMode == "pinned-game";
        PinnedGamePicker.Visibility = pinnedMode ? Visibility.Visible : Visibility.Collapsed;
        if (!pinnedMode) return;

        var options = _bookmarkService.GetAllGames()
            .Select(game => new GuideGameOption(game.Id, game.GameName)).ToList();
        if (options.SequenceEqual(_pinnedGameOptions)) return;

        _updatingPinnedGamePicker = true;
        try
        {
            _pinnedGameOptions = options;
            var items = options.Select(option => new ComboBoxItem { Content = option.Name, Tag = option }).ToList();
            PinnedGamePicker.ItemsSource = items;
            PinnedGamePicker.SelectedItem = items.FirstOrDefault(item => item.Tag is GuideGameOption option && option.Id == _pinnedGameId);
        }
        finally { _updatingPinnedGamePicker = false; }
    }

    private void PinnedGamePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_allowClose || _updatingPinnedGamePicker || BookmarkGroupingMode != "pinned-game" ||
            SelectedPinnedGame is not { } game) return;

        _pinnedGameId = game.Id;
        try { _preferences.Save(PinnedGameKey, game.Id.ToString(CultureInfo.InvariantCulture)); }
        catch (Exception ex) { Log.Warning(ex, "Could not save the pinned guide game"); }
        RefreshBookmarksPanel();
    }

    private void RefreshBookmarksPanel()
    {
        if (_allowClose) return;
        var allBookmarks = string.IsNullOrWhiteSpace(_viewModel.BookmarkSearchText)
            ? _bookmarkService.GetAll()
            : _bookmarkService.Search(_viewModel.BookmarkSearchText);

        RefreshPinnedGamePicker();
        var mode = BookmarkGroupingMode;
        var guideGame = GetGuideGame();
        GuideGameStatusText.Text = mode switch
        {
            "follow-game" => guideGame is not null
                ? $"正在跟随：{guideGame.Name}"
                : "未检测到运行中的已配置游戏，显示全部收藏",
            "pinned-game" when guideGame is null => _pinnedGameOptions.Count == 0
                ? "请先在设置中添加游戏；目前显示全部收藏。"
                : "请选择要查看的游戏；目前显示全部收藏。",
            _ => ""
        };
        GuideGameStatusText.Visibility = GuideGameStatusText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshGuideResume(guideGame?.Id);
        allBookmarks = GameGuideScope.Filter(allBookmarks, guideGame?.Id);
        _bookmarkRootNodes = new ObservableCollection<BookmarkTreeNode>();

        if (guideGame is not null)
        {
            var scope = new BookmarkTreeNode
            {
                IconGlyph = "\uE7FC",
                Label = string.IsNullOrWhiteSpace(_viewModel.BookmarkSearchText)
                    ? $"{guideGame.Name}攻略 ({allBookmarks.Count})"
                    : $"{guideGame.Name}内搜索 ({allBookmarks.Count})",
                IsFolder = true
            };
            foreach (var bookmark in allBookmarks) scope.Children.Add(CreateBookmarkNode(bookmark));
            _bookmarkRootNodes.Add(scope);
        }
        else if (!string.IsNullOrWhiteSpace(_viewModel.BookmarkSearchText))
        {
            var searchFolder = new BookmarkTreeNode
            {
                IconGlyph = "\uE721",
                Label = $"搜索结果 ({allBookmarks.Count})",
                IsFolder = true
            };
            foreach (var bm in allBookmarks)
            {
                searchFolder.Children.Add(CreateBookmarkNode(bm));
            }
            _bookmarkRootNodes.Add(searchFolder);
        }
        else if (BookmarkGroupingMode != "folder")
        {
            var gameNodes = new Dictionary<int, BookmarkTreeNode>();
            foreach (var game in _bookmarkService.GetAllGames())
            {
                var node = new BookmarkTreeNode { IconGlyph = "\uE7FC", Label = game.GameName, IsFolder = true };
                gameNodes[game.Id] = node;
                _bookmarkRootNodes.Add(node);
            }

            var general = new BookmarkTreeNode { IconGlyph = "\uE8B7", Label = "通用收藏", IsFolder = true };
            var legacyNodes = new Dictionary<int, BookmarkTreeNode>();
            foreach (var bm in allBookmarks)
            {
                BookmarkTreeNode target;
                if (bm.GameConfigId is int gameId && gameNodes.TryGetValue(gameId, out var gameNode))
                    target = gameNode;
                else if (bm.GameId is int legacyId && !string.IsNullOrEmpty(bm.GameName))
                {
                    if (!legacyNodes.TryGetValue(legacyId, out var legacyNode))
                    {
                        legacyNode = new BookmarkTreeNode { IconGlyph = "\uE8B7", Label = bm.GameName + "（历史游戏）", IsFolder = true };
                        legacyNodes[legacyId] = legacyNode;
                        _bookmarkRootNodes.Add(legacyNode);
                    }
                    target = legacyNode;
                }
                else target = general;
                target.Children.Add(CreateBookmarkNode(bm));
            }
            _bookmarkRootNodes.Add(general);
            foreach (var node in _bookmarkRootNodes)
                node.Label = $"{node.Label}  ({node.Children.Count})";
        }
        else
        {
            // Build folder nodes (including empty folders)
            var folderNodes = new Dictionary<int, BookmarkTreeNode>();
            foreach (var f in _bookmarkService.GetAllFolders())
            {
                var node = new BookmarkTreeNode
                {
                    IconGlyph = "\uE8B7",
                    Label = f.Name,
                    IsFolder = true,
                    FolderId = f.Id
                };
                folderNodes[f.Id] = node;
                _bookmarkRootNodes.Add(node);
            }

            // Add "未分类" folder
            var uncategorizedNode = new BookmarkTreeNode
            {
                IconGlyph = "\uE8B7",
                Label = "未分类",
                IsFolder = true,
                FolderId = 0
            };
            _bookmarkRootNodes.Add(uncategorizedNode);

            // Distribute bookmarks into folders
            foreach (var bm in allBookmarks)
            {
                var targetNode = bm.FolderId.HasValue && folderNodes.TryGetValue(bm.FolderId.Value, out var fn)
                    ? fn : uncategorizedNode;
                targetNode.Children.Add(CreateBookmarkNode(bm));
            }

            // Update labels with counts
            foreach (var node in _bookmarkRootNodes)
            {
                node.Label = $"{node.Label}  ({node.Children.Count})";
            }
        }

        BookmarksTreeView.ItemsSource = _bookmarkRootNodes;
    }

    private sealed class GuideAutosaveSession(int gameId, string mode, TabItem tab,
        string sourceUrl, GameGuideResume position)
    {
        public int GameId { get; } = gameId;
        public string Mode { get; } = mode;
        public TabItem Tab { get; } = tab;
        public string SourceUrl { get; } = sourceUrl;
        public GameGuideResume Position { get; set; } = position;
    }

    private void StopGuideAutosave()
    {
        if (_guideAutosave is { } session)
            session.Tab.PropertyChanged -= OnGuideAutosaveTabChanged;
        _guideAutosave = null;
        _guideAutosaveTimer.Stop();
        AutoGuideResumeButton.Content = "自动记进度";
    }

    private void OnGuideAutosaveTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TabItem.Url) && _guideAutosave is { } session &&
            ReferenceEquals(sender, session.Tab) && session.Tab.Url != session.SourceUrl)
            StopGuideAutosaveAfterNavigation();
    }

    private void StopGuideAutosaveAfterNavigation()
    {
        StopGuideAutosave();
        MomentStatusText.Text = "已离开原视频，保留上一次进度";
    }

    private void RefreshGuideResume(int? gameId)
    {
        if (_guideAutosave is { } session && (session.GameId != gameId || session.Mode != BookmarkGroupingMode))
        {
            StopGuideAutosave();
            MomentStatusText.Text = "攻略范围已切换，保留上一次进度";
        }
        GuideResumeActions.Visibility = gameId.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (gameId is not int id) return;
        SaveGuideResumeButton.IsEnabled = !_savingGuideResume;
        AutoGuideResumeButton.IsEnabled = !_savingGuideResume;
        GameGuideResume? position = null;
        try { position = _guideResumes.Read(id); }
        catch (Exception ex) { Log.Warning(ex, "Could not read the guide resume point"); }
        OpenGuideResumeButton.IsEnabled = position is not null;
        ToolTipService.SetToolTip(OpenGuideResumeButton, position is null ? "还没有为这个游戏保存的续播点" :
            $"{position.Title} · {BilibiliMomentLink.FormatTime(position.Seconds)}");
    }

    private async void SaveGuideResume_Click(object sender, RoutedEventArgs e) =>
        await SaveGuideResumeAsync(autoSave: false);

    private async void AutoGuideResume_Click(object sender, RoutedEventArgs e)
    {
        if (_guideAutosave is not null)
        {
            StopGuideAutosave();
            MomentStatusText.Text = "已停止自动记录，保留上一次进度";
            return;
        }
        await SaveGuideResumeAsync(autoSave: true);
    }

    private async Task SaveGuideResumeAsync(bool autoSave)
    {
        if (_savingGuideResume || GetGuideGame() is not { } game || _tabManager.ActiveTab is not { } tab) return;
        var mode = BookmarkGroupingMode;
        var sourceUrl = tab.Url;
        _savingGuideResume = true;
        SaveGuideResumeButton.IsEnabled = false;
        AutoGuideResumeButton.IsEnabled = false;
        try
        {
            var position = await _viewModel.ReadGuidePositionAsync();
            if (_allowClose) return;
            if (BookmarkGroupingMode != mode || GetGuideGame()?.Id != game.Id)
                MomentStatusText.Text = "攻略范围已切换，未修改续播点";
            else if (position is null || !ReferenceEquals(tab, _tabManager.ActiveTab) || tab.Url != sourceUrl)
                MomentStatusText.Text = "请先打开已加载的 B 站攻略视频";
            else if (_guideResumes.Save(game.Id, position))
            {
                if (autoSave)
                {
                    StopGuideAutosave();
                    _guideAutosave = new GuideAutosaveSession(game.Id, mode, tab, sourceUrl, position);
                    tab.PropertyChanged += OnGuideAutosaveTabChanged;
                    _guideAutosaveTimer.Start();
                    AutoGuideResumeButton.Content = "停止自动记";
                }
                else if (_guideAutosave is { } session && session.GameId == game.Id && session.Mode == mode &&
                         ReferenceEquals(session.Tab, tab) && session.SourceUrl == sourceUrl)
                    session.Position = position;
                else
                    StopGuideAutosave();
                var suffix = _guideAutosave is not null ? "，此标签页会自动更新" : "";
                MomentStatusText.Text = $"已为 {game.Name} 保存 {BilibiliMomentLink.FormatTime(position.Seconds)}{suffix}";
            }
            else
                MomentStatusText.Text = "游戏配置已删除，未保存续播点";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not save the guide resume point");
            if (!_allowClose) MomentStatusText.Text = "保存续播点失败，请重试";
        }
        finally
        {
            _savingGuideResume = false;
            if (!_allowClose)
                RefreshGuideResume(GetGuideGame()?.Id);
        }
    }

    private async void AutoGuideResume_Tick(DispatcherQueueTimer sender, object args)
    {
        if (_allowClose || _savingGuideResume || _guideAutosavePending || _guideAutosave is not { } session) return;
        if (GetGuideGame()?.Id != session.GameId || BookmarkGroupingMode != session.Mode)
        {
            RefreshGuideResume(GetGuideGame()?.Id);
            return;
        }
        if (!_tabManager.Tabs.Contains(session.Tab) || session.Tab.Url != session.SourceUrl)
        {
            StopGuideAutosaveAfterNavigation();
            return;
        }
        // Only the active player's API is read. Switching tabs pauses sampling
        // without enrolling the tab the user just switched to.
        if (!ReferenceEquals(session.Tab, _tabManager.ActiveTab)) return;

        _guideAutosavePending = true;
        try
        {
            var position = await _viewModel.ReadGuidePositionAsync();
            if (_allowClose || _savingGuideResume || !ReferenceEquals(_guideAutosave, session) ||
                GetGuideGame()?.Id != session.GameId || BookmarkGroupingMode != session.Mode ||
                !ReferenceEquals(session.Tab, _tabManager.ActiveTab) || session.Tab.Url != session.SourceUrl ||
                position is null || position.Seconds - session.Position.Seconds < 10)
                return;

            if (_guideResumes.Advance(session.GameId, session.Position, position))
            {
                session.Position = position;
                MomentStatusText.Text = $"已自动记录 {BilibiliMomentLink.FormatTime(position.Seconds)}";
                ToolTipService.SetToolTip(OpenGuideResumeButton,
                    $"{position.Title} · {BilibiliMomentLink.FormatTime(position.Seconds)}");
            }
            else
            {
                StopGuideAutosave();
                MomentStatusText.Text = "续播点已从别处修改，已停止自动记录";
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not update the automatic guide resume point");
            if (!_allowClose && ReferenceEquals(_guideAutosave, session))
            {
                StopGuideAutosave();
                MomentStatusText.Text = "自动记录失败，已保留之前的进度";
            }
        }
        finally { _guideAutosavePending = false; }
    }

    private void OpenGuideResume_Click(object sender, RoutedEventArgs e)
    {
        if (GetGuideGame()?.Id is not int id) return;
        try
        {
            var position = _guideResumes.Read(id);
            if (position is null || !BilibiliMomentLink.IsVideoUrl(position.Url)) return;
            var tab = _tabManager.AddTab(position.Url);
            _viewModel.SelectTabCommand.Execute(tab);
            NavBarControl.SetUrl(tab.Url);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not open the guide resume point");
            MomentStatusText.Text = "无法打开续播点，请重试";
        }
    }

    private static BookmarkTreeNode CreateBookmarkNode(Bookmark bm)
    {
        return new BookmarkTreeNode
        {
            IconGlyph = "\uE7F4",
            Label = bm.Title,
            SubLabel = string.Join(" · ", new[] { bm.GameName, bm.Tags, bm.Url }
                .Where(value => !string.IsNullOrWhiteSpace(value))),
            Bookmark = bm
        };
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _viewModel.SearchBookmarksCommand.Execute(args.QueryText);
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_viewModel != null && args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            _viewModel.SearchBookmarksCommand.Execute(sender.Text);
    }

    private void BookmarkGrouping_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_allowClose || BookmarkGrouping.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        try { _preferences.Save(BookmarkGroupingKey, mode); }
        catch (Exception ex) { Log.Warning(ex, "Could not save the bookmark grouping"); }
        RefreshBookmarksPanel();
    }

    private void BookmarksTreeView_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is BookmarkTreeNode { Bookmark: not null } node)
            OpenBookmark(node.Bookmark);
    }

    private void OpenBookmark(Bookmark bookmark, bool forceNew = false)
    {
        var tab = (forceNew ? null : BookmarkTabReuse.Find(_tabManager.Tabs, _tabManager.ActiveTab,
            bookmark.Url, candidate => candidate.Url)) ?? _tabManager.AddTab(bookmark.Url);
        _viewModel.SelectTabCommand.Execute(tab);
        NavBarControl.SetUrl(tab.Url);
    }

    // ── Folder & Context Menu ──────────────────────────

    private async void NewFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "新建文件夹",
            PrimaryButtonText = "创建",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            Content = new TextBox { PlaceholderText = "输入文件夹名称" },
            XamlRoot = Content.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            var name = ((TextBox)dialog.Content).Text.Trim();
            if (!string.IsNullOrWhiteSpace(name))
            {
                _bookmarkService.AddFolder(name);
                RefreshBookmarksPanel();
            }
        }
    }

    private void BookmarksTreeView_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        var node = FindTreeViewNode(e.OriginalSource as DependencyObject);
        if (node == null) return;

        if (node.IsFolder && node.FolderId > 0)
            ShowFolderMenu(node, (FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
        else if (node.Bookmark != null)
            ShowBookmarkMenu(node, (FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
    }

    private void ShowFolderMenu(BookmarkTreeNode folderNode, FrameworkElement target, Windows.Foundation.Point offset)
    {
        var folder = _bookmarkService.GetAllFolders().FirstOrDefault(f => f.Id == folderNode.FolderId);
        if (folder == null) return;
        var menu = new MenuFlyout();

        var renameItem = new MenuFlyoutItem { Text = "重命名" };
        renameItem.Click += async (s, args) =>
        {
            var dialog = new ContentDialog
            {
                Title = "重命名文件夹",
                PrimaryButtonText = "确定",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Primary,
                Content = new TextBox { Text = folder.Name },
                XamlRoot = Content.XamlRoot
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                var name = ((TextBox)dialog.Content).Text.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    _bookmarkService.RenameFolder(folderNode.FolderId, name);
                    RefreshBookmarksPanel();
                }
            }
        };
        menu.Items.Add(renameItem);

        var deleteItem = new MenuFlyoutItem { Text = "删除文件夹" };
        deleteItem.Click += (s, args) =>
        {
            _bookmarkService.DeleteFolder(folderNode.FolderId);
            RefreshBookmarksPanel();
        };
        menu.Items.Add(deleteItem);

        menu.ShowAt(target, offset);
    }

    private void ShowBookmarkMenu(BookmarkTreeNode bookmarkNode, FrameworkElement target, Windows.Foundation.Point offset)
    {
        var menu = new MenuFlyout();
        var openNewItem = new MenuFlyoutItem { Text = "在新标签页打开" };
        openNewItem.Click += (s, args) => OpenBookmark(bookmarkNode.Bookmark!, forceNew: true);
        menu.Items.Add(openNewItem);
        menu.Items.Add(new MenuFlyoutSeparator());

        var editItem = new MenuFlyoutItem { Text = "编辑收藏" };
        editItem.Click += async (s, args) => await EditBookmarkAsync(bookmarkNode.Bookmark!);
        menu.Items.Add(editItem);

        // Move to folder submenu
        var moveSubMenu = new MenuFlyoutSubItem { Text = "移动到..." };
        var folders = _bookmarkService.GetAllFolders();

        var uncategorizedItem = new MenuFlyoutItem { Text = "未分类" };
        uncategorizedItem.Click += (s, args) =>
        {
            _bookmarkService.MoveBookmarkToFolder(bookmarkNode.Bookmark!.Id, null);
            RefreshBookmarksPanel();
        };
        moveSubMenu.Items.Add(uncategorizedItem);

        if (folders.Count > 0)
        {
            moveSubMenu.Items.Add(new MenuFlyoutSeparator());
            foreach (var f in folders)
            {
                var item = new MenuFlyoutItem { Text = f.Name };
                var folderId = f.Id;
                item.Click += (s, args) =>
                {
                    _bookmarkService.MoveBookmarkToFolder(bookmarkNode.Bookmark!.Id, folderId);
                    RefreshBookmarksPanel();
                };
                moveSubMenu.Items.Add(item);
            }
        }
        menu.Items.Add(moveSubMenu);

        menu.Items.Add(new MenuFlyoutSeparator());

        var deleteItem = new MenuFlyoutItem { Text = "删除收藏" };
        deleteItem.Click += (s, args) =>
        {
            _bookmarkService.Delete(bookmarkNode.Bookmark!.Id);
            RefreshBookmarksPanel();
        };
        menu.Items.Add(deleteItem);

        menu.ShowAt(target, offset);
    }

    private sealed record BookmarkChoice(int? Id, string Name);

    private async Task EditBookmarkAsync(Bookmark bookmark)
    {
        var titleBox = new TextBox { Header = "标题", Text = bookmark.Title };
        var tagsBox = new TextBox { Header = "标签", PlaceholderText = "例如：Boss、收集、支线", Text = bookmark.Tags ?? "" };
        var notesBox = new TextBox { Header = "备注", Text = bookmark.Notes ?? "", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 120 };
        var games = new List<BookmarkChoice> { new(null, "通用收藏") };
        games.AddRange(_bookmarkService.GetAllGames().Select(g => new BookmarkChoice(g.Id, g.GameName)));
        // Keep unmapped historical associations until the user explicitly changes them.
        if (bookmark.GameId != null && bookmark.GameConfigId == null)
            games.Add(new(-1, bookmark.GameName ?? "历史游戏"));
        var gameBox = new ComboBox { Header = "所属游戏", ItemsSource = games, DisplayMemberPath = "Name",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedItem = games.FirstOrDefault(g => g.Id == (bookmark.GameConfigId ?? (bookmark.GameId != null ? -1 : null))) ?? games[0] };
        var folders = new List<BookmarkChoice> { new(null, "未分类") };
        folders.AddRange(_bookmarkService.GetAllFolders().Select(f => new BookmarkChoice(f.Id, f.Name)));
        var folderBox = new ComboBox { Header = "文件夹", ItemsSource = folders, DisplayMemberPath = "Name",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedItem = folders.FirstOrDefault(f => f.Id == bookmark.FolderId) ?? folders[0] };
        var errorText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var dialog = new ContentDialog
        {
            Title = "编辑收藏", PrimaryButtonText = "保存", CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = Content.XamlRoot,
            Content = new ScrollViewer
            {
                MaxHeight = 420,
                Content = new StackPanel { Spacing = 10, Children = { titleBox, gameBox, folderBox, tagsBox, notesBox, errorText } }
            }
        };
        dialog.PrimaryButtonClick += (s, args) =>
        {
            if (string.IsNullOrWhiteSpace(titleBox.Text))
            {
                errorText.Text = "请输入收藏标题。";
                args.Cancel = true;
            }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var selectedGameId = (gameBox.SelectedItem as BookmarkChoice)?.Id;
        bookmark.Title = titleBox.Text.Trim();
        bookmark.Tags = tagsBox.Text.Trim();
        bookmark.Notes = notesBox.Text.Trim();
        if (selectedGameId != -1)
        {
            bookmark.GameId = null;
            bookmark.GameConfigId = selectedGameId;
        }
        bookmark.FolderId = (folderBox.SelectedItem as BookmarkChoice)?.Id;
        try
        {
            _bookmarkService.Update(bookmark);
            MomentStatusText.Text = "收藏已保存";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Bookmark edit failed");
            MomentStatusText.Text = "收藏保存失败，请重试";
            RefreshBookmarksPanel();
        }
    }

    private static BookmarkTreeNode? FindTreeViewNode(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is TreeViewItem tvi && tvi.DataContext is BookmarkTreeNode node)
                return node;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }
}
