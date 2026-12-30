using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GuideAssistant.Data;
using GuideAssistant.Models;
using GuideAssistant.Services;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace GuideAssistant.Views;

public sealed partial class GameConfigPage : Page
{
    private readonly GameRepository _repo;
    private readonly GameDetector _detector;
    private readonly HotkeyConfigManager _hotkeys;
    private readonly BookmarkService _bookmarks;
    private readonly WindowId _windowId;
    private readonly Func<string?> _getSavedLayoutPresetId;
    private GameConfig[] _allGames = Array.Empty<GameConfig>();
    public event Action? GamesChanged;

    public GameConfigPage(GameRepository repo, GameDetector detector, HotkeyConfigManager hotkeys,
        BookmarkService bookmarks, WindowId windowId, Func<string?> getSavedLayoutPresetId)
    {
        InitializeComponent();
        _repo = repo;
        _detector = detector;
        _hotkeys = hotkeys;
        _bookmarks = bookmarks;
        _windowId = windowId;
        _getSavedLayoutPresetId = getSavedLayoutPresetId;
        LoadGames();
    }

    private void NotifyGameConfigurationsChanged()
    {
        LoadGames();
        _detector.ReloadConfigs();
        GamesChanged?.Invoke();
    }

    private async Task ShowInvalidGameAsync()
    {
        await new ContentDialog
        {
            Title = "游戏配置不完整",
            Content = "请填写游戏名称和游戏可执行文件（.exe）的完整路径。",
            CloseButtonText = "知道了",
            XamlRoot = this.XamlRoot
        }.ShowAsync();
    }

    private void LoadGames()
    {
        _allGames = _repo.GetAll().ToArray();
        ApplyGameFilter();
    }

    private void ApplyGameFilter()
    {
        if (GameSearchBox is null || GameList is null) return;

        var query = GameSearchBox.Text;
        GameList.ItemsSource = string.IsNullOrEmpty(query)
            ? _allGames
            : _allGames.Where(game =>
                game.GameName?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                game.GamePath?.Contains(query, StringComparison.OrdinalIgnoreCase) == true).ToArray();
    }

    private void GameSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyGameFilter();
    }

    private void GameSearchBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && !string.IsNullOrEmpty(GameSearchBox.Text))
        {
            GameSearchBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void GameList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        PreviewWorkspaceBtn.IsEnabled = GameList.SelectedItem is GameConfig;
    }

    private async void PreviewWorkspaceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (GameList.SelectedItem is not GameConfig config || XamlRoot is not { } xamlRoot) return;

        var defaultHotkeys = _hotkeys.GetBindingsForScope(null).ToArray();
        var gameHotkeys = _hotkeys.GetBindingsForScope(config.Id).ToList();
        var gameActions = gameHotkeys.Select(binding => binding.ActionName).ToHashSet(StringComparer.Ordinal);
        // Keep globally bound actions that are cleared in this game unbound in the preview.
        gameHotkeys.AddRange(defaultHotkeys.Where(binding => !gameActions.Contains(binding.ActionName))
            .Select(binding => new HotkeyBinding
            {
                ActionName = binding.ActionName,
                ActionDisplay = binding.ActionDisplay,
                VirtualKey = 0,
                Modifiers = 0,
                DisplayText = string.Empty
            }));
        var gameProfile = new HotkeyProfile { GameConfigId = config.Id, Bindings = gameHotkeys };

        var presetId = _getSavedLayoutPresetId();
        var defaultLayout = WorkspaceLayoutService.GetBuiltInPresets()
            .FirstOrDefault(preset => preset.PresetId == presetId);
        var bounds = DisplayArea.GetFromWindowId(_windowId, DisplayAreaFallback.Nearest)?.OuterBounds;
        var monitors = bounds is { } rect
            ? new[] { new ScreenRect(rect.X, rect.Y, rect.Width, rect.Height) }
            : Array.Empty<ScreenRect>();

        var request = new WorkspaceSwitchRequest(
            ActiveGame: config,
            DefaultHotkeys: defaultHotkeys,
            GameHotkeyProfiles: new[] { gameProfile },
            SavedLayouts: Array.Empty<WorkspaceLayoutProfile>(),
            DefaultLayout: defaultLayout,
            Monitors: monitors,
            TargetDpiScale: xamlRoot.RasterizationScale,
            Bookmarks: _bookmarks.GetAll(),
            LastVideoUrl: null,
            LastVideoSeconds: 0,
            LastVideoDurationSeconds: 0);
        var plan = new GameWorkspaceSwitcher().SwitchTo(request);
        var hotkeyCount = plan.EffectiveHotkeys.Count(binding => binding.VirtualKey != 0);
        var resumeUrl = string.IsNullOrWhiteSpace(plan.ResumeVideoUrl) ? "无" : plan.ResumeVideoUrl;

        await new ContentDialog
        {
            Title = "工作区预览",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = $"游戏：{plan.GameName}", TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = $"有效快捷键：{hotkeyCount}" },
                    new TextBlock { Text = $"布局预设：{plan.Layout.DisplayName}", TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = $"游戏收藏：{plan.ScopedBookmarks.Count}" },
                    new TextBlock { Text = $"自动续播地址：{resumeUrl}", TextWrapping = TextWrapping.Wrap }
                }
            },
            CloseButtonText = "关闭",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot
        }.ShowAsync();
    }

    private async void CopyGamesMdBtn_Click(object sender, RoutedEventArgs e)
    {
        static string EscapeCell(string? value) =>
            (value ?? string.Empty).ReplaceLineEndings(" ").Replace("|", "\\|");

        string title;
        string message;
        try
        {
            var games = _repo.GetAll();
            var markdown = new StringBuilder()
                .AppendLine("# 游戏清单")
                .AppendLine()
                .AppendLine("| 游戏名称 | 可执行文件路径 |")
                .AppendLine("| --- | --- |");

            foreach (var game in games)
            {
                markdown.AppendLine($"| {EscapeCell(game.GameName)} | {EscapeCell(game.GamePath)} |");
            }

            var package = new DataPackage();
            package.SetText(markdown.ToString());
            Clipboard.SetContent(package);
            Clipboard.Flush();

            title = "已复制游戏清单";
            message = $"已将 {games.Count} 个游戏配置复制到剪贴板。";
        }
        catch (Exception)
        {
            title = "复制失败";
            message = "无法将游戏清单复制到剪贴板。";
        }

        await new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "关闭",
            XamlRoot = this.XamlRoot
        }.ShowAsync();
    }

    private async void CopyGamesCsvBtn_Click(object sender, RoutedEventArgs e)
    {
        static string EscapeCell(string? value)
        {
            value ??= string.Empty;
            return value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
                ? "\"" + value.Replace("\"", "\"\"") + "\""
                : value;
        }

        string title;
        string message;
        try
        {
            var games = _repo.GetAll();
            var csv = new StringBuilder("GameName,GamePath\r\n");

            foreach (var game in games)
            {
                csv.Append($"{EscapeCell(game.GameName)},{EscapeCell(game.GamePath)}\r\n");
            }

            var package = new DataPackage();
            package.SetText(csv.ToString());
            Clipboard.SetContent(package);
            Clipboard.Flush();

            title = "已复制游戏清单 (CSV)";
            message = $"已将 {games.Count} 个游戏配置复制到剪贴板。";
        }
        catch (Exception)
        {
            title = "复制失败";
            message = "无法将游戏清单复制到剪贴板。";
        }

        await new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "关闭",
            XamlRoot = this.XamlRoot
        }.ShowAsync();
    }

    private async void CopyGamesJsonBtn_Click(object sender, RoutedEventArgs e)
    {
        string title;
        string message;
        try
        {
            var games = _repo.GetAll();
            var entries = games.Select(game => new
            {
                gameName = game.GameName ?? string.Empty,
                gamePath = game.GamePath ?? string.Empty
            });
            var json = JsonSerializer.Serialize(entries, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });

            var package = new DataPackage();
            package.SetText(json);
            Clipboard.SetContent(package);
            Clipboard.Flush();

            title = "已复制游戏清单 (JSON)";
            message = $"已将 {games.Count} 个游戏配置复制到剪贴板。";
        }
        catch (Exception)
        {
            title = "复制失败";
            message = "无法将游戏清单复制到剪贴板。";
        }

        await new ContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "关闭",
            XamlRoot = this.XamlRoot
        }.ShowAsync();
    }

    private async void AddBtn_Click(object sender, RoutedEventArgs e)
    {
        var nameBox = new TextBox { PlaceholderText = "游戏名称", Margin = new Thickness(0, 0, 0, 8) };
        var pathBox = new TextBox { PlaceholderText = "游戏 exe 路径", Margin = new Thickness(0, 0, 0, 8) };
        var helperBox = new TextBox { PlaceholderText = "辅助器 exe 路径 (可选)", Margin = new Thickness(0, 0, 0, 8) };
        var argsBox = new TextBox { PlaceholderText = "启动参数 (可选)" };
        var autoDetect = new CheckBox { Content = "检测到游戏时自动应用专属快捷键", IsChecked = true };

        var dialog = new ContentDialog
        {
            Title = "添加游戏",
            Content = new StackPanel
            {
                Spacing = 4,
                Children = { nameBox, pathBox, helperBox, argsBox, autoDetect }
            },
            PrimaryButtonText = "添加",
            CloseButtonText = "取消",
            XamlRoot = this.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text) ||
                !pathBox.Text.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                await ShowInvalidGameAsync();
                return;
            }
            _repo.Add(new GameConfig
            {
                GameName = nameBox.Text.Trim(),
                GamePath = pathBox.Text.Trim(),
                HelperPath = helperBox.Text.Trim(),
                LaunchArgs = argsBox.Text.Trim(),
                AutoDetect = autoDetect.IsChecked == true
            });
            NotifyGameConfigurationsChanged();
        }
    }

    private async void EditBtn_Click(object sender, RoutedEventArgs e)
    {
        if (GameList.SelectedItem is not GameConfig config) return;

        var nameBox = new TextBox { Text = config.GameName, Margin = new Thickness(0, 0, 0, 8) };
        var pathBox = new TextBox { Text = config.GamePath, Margin = new Thickness(0, 0, 0, 8) };
        var helperBox = new TextBox { Text = config.HelperPath ?? "", Margin = new Thickness(0, 0, 0, 8) };
        var argsBox = new TextBox { Text = config.LaunchArgs ?? "" };
        var autoDetect = new CheckBox { Content = "检测到游戏时自动应用专属快捷键", IsChecked = config.AutoDetect };

        var dialog = new ContentDialog
        {
            Title = "编辑游戏配置",
            Content = new StackPanel
            {
                Spacing = 4,
                Children = { nameBox, pathBox, helperBox, argsBox, autoDetect }
            },
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            XamlRoot = this.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text) ||
                !pathBox.Text.Trim().EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                await ShowInvalidGameAsync();
                return;
            }
            config.GameName = nameBox.Text.Trim();
            config.GamePath = pathBox.Text.Trim();
            config.HelperPath = helperBox.Text.Trim();
            config.LaunchArgs = argsBox.Text.Trim();
            config.AutoDetect = autoDetect.IsChecked == true;
            _repo.Update(config);
            NotifyGameConfigurationsChanged();
        }
    }

    private async void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (GameList.SelectedItem is not GameConfig config) return;
        var dialog = new ContentDialog
        {
            Title = "删除游戏配置",
            Content = $"删除“{config.GameName}”及其专属快捷键覆盖？全局方案不会受到影响。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        _repo.Delete(config.Id);
        _hotkeys.ResetGameProfile(config.Id);
        NotifyGameConfigurationsChanged();
    }
}
