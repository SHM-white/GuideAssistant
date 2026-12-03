using System.Diagnostics;
using GuideAssistant.Data;
using GuideAssistant.Helpers;
using GuideAssistant.Models;
using GuideAssistant.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GuideAssistant.Views;

public sealed partial class GameConfigPage : Page
{
    private readonly GameRepository _repo;
    private readonly GameDetector _detector;
    private readonly HotkeyConfigManager _hotkeys;
    public event Action? GamesChanged;
    private bool _watchingDetection;

    public GameConfigPage(GameRepository repo, GameDetector detector, HotkeyConfigManager hotkeys)
    {
        InitializeComponent();
        _repo = repo;
        _detector = detector;
        _hotkeys = hotkeys;
        LoadGames();
        Loaded += (_, _) => StartWatchingDetection();
        Unloaded += (_, _) => StopWatchingDetection();
    }

    private void StartWatchingDetection()
    {
        if (_watchingDetection) return;
        _watchingDetection = true;
        _detector.StatusChanged += OnDetectorStatusChanged;
        RefreshDetectionStatus();
    }

    internal void StopWatchingDetection()
    {
        if (!_watchingDetection) return;
        _watchingDetection = false;
        _detector.StatusChanged -= OnDetectorStatusChanged;
    }

    private void OnDetectorStatusChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_watchingDetection) RefreshDetectionStatus();
        });
    }

    private void RefreshDetectionStatus()
    {
        var status = _detector.Status;
        RunningGamesText.Text = status.TrackedPathCount == 0
            ? "未监测游戏：请设置完整 EXE 路径并开启自动检测。"
            : string.IsNullOrEmpty(status.RunningGameNames)
                ? $"已监测 {status.TrackedPathCount} 个 EXE，未匹配到运行中的游戏。"
                : $"已识别运行中的游戏：{status.RunningGameNames}";
        HotkeyStatusText.Text = status.ForegroundGameName is { } foreground
            ? $"当前快捷键方案：{foreground}（游戏在前台）"
            : "当前快捷键方案：全局默认";
        GuideStatusText.Text = status.GuideGameName is { } guide
            ? $"当前攻略归属：{guide}"
            : "当前攻略归属：未关联游戏";
    }

    private void NotifyGameConfigurationsChanged()
    {
        LoadGames();
        _detector.ReloadConfigs();
        GamesChanged?.Invoke();
    }

    private void LoadGames()
    {
        GameList.ItemsSource = _repo.GetAll();
    }

    private async void AddBtn_Click(object sender, RoutedEventArgs e)
    {
        if (await ShowGameEditorAsync(null) is not { } game) return;
        _repo.Add(game);
        NotifyGameConfigurationsChanged();
    }

    private async void EditBtn_Click(object sender, RoutedEventArgs e)
    {
        if (GameList.SelectedItem is not GameConfig existing) return;
        if (await ShowGameEditorAsync(existing) is not { } game) return;
        _repo.Update(game);
        NotifyGameConfigurationsChanged();
    }

    private async Task<GameConfig?> ShowGameEditorAsync(GameConfig? existing)
    {
        const int captureDelay = 5;
        var nameBox = new TextBox { Header = "游戏名称", Text = existing?.GameName ?? "" };
        var pathBox = new TextBox { Header = "游戏 EXE 完整路径", Text = existing?.GamePath ?? "" };
        var captureButton = new Button { Content = $"从前台获取 EXE（{captureDelay} 秒）" };
        var captureHint = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var helperBox = new TextBox { Header = "辅助器 EXE 路径（可选）", Text = existing?.HelperPath ?? "" };
        var argsBox = new TextBox { Header = "启动参数（可选）", Text = existing?.LaunchArgs ?? "" };
        var autoDetect = new CheckBox
        {
            Content = "启用自动检测（快捷键与攻略联动）",
            IsChecked = existing?.AutoDetect ?? true
        };

        var dialog = new ContentDialog
        {
            Title = existing is null ? "添加游戏" : "编辑游戏配置",
            Content = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children = { nameBox, pathBox, captureButton, captureHint, helperBox, argsBox, autoDetect }
                }
            },
            PrimaryButtonText = existing is null ? "添加" : "保存",
            CloseButtonText = "取消",
            XamlRoot = this.XamlRoot
        };

        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.IsRepeating = true;
        var elapsed = new Stopwatch();
        captureButton.Click += (_, _) =>
        {
            captureButton.IsEnabled = false;
            pathBox.IsReadOnly = true;
            dialog.IsPrimaryButtonEnabled = false;
            captureHint.Text = $"请切到游戏窗口并保持前台，还有 {captureDelay} 秒。";
            elapsed.Restart();
            timer.Start();
        };

        void OnCaptureTick(DispatcherQueueTimer sender, object args)
        {
            var remaining = (int)Math.Ceiling(captureDelay - elapsed.Elapsed.TotalSeconds);
            if (remaining > 0)
            {
                captureHint.Text = $"请切到游戏窗口并保持前台，还有 {remaining} 秒。";
                return;
            }

            sender.Stop();
            elapsed.Stop();
            var hwnd = Win32Helper.GetForegroundWindow();
            uint pid = 0;
            if (hwnd != IntPtr.Zero) Win32Helper.GetWindowThreadProcessId(hwnd, out pid);
            var path = pid != 0 && pid != (uint)Environment.ProcessId
                ? GameExecutablePath.ReadProcessPath(unchecked((int)pid))
                : null;
            if (path is not null && Win32Helper.GetForegroundWindow() == hwnd)
            {
                pathBox.Text = path;
                if (string.IsNullOrWhiteSpace(nameBox.Text)) nameBox.Text = System.IO.Path.GetFileNameWithoutExtension(path);
                captureHint.Text = "已填入前台窗口的 EXE。请核对它是游戏本体，不是启动器，再保存。";
            }
            else
            {
                captureHint.Text = "没能读取前台 EXE。请切到游戏后重试，或手动填写完整路径。";
            }
            captureButton.IsEnabled = true;
            pathBox.IsReadOnly = false;
            dialog.IsPrimaryButtonEnabled = true;
        }

        string? savedPath = null;
        dialog.PrimaryButtonClick += (_, args) =>
        {
            savedPath = GameExecutablePath.Normalize(pathBox.Text);
            if (!string.IsNullOrWhiteSpace(nameBox.Text) && savedPath is not null) return;
            args.Cancel = true;
            captureHint.Text = "请填写游戏名称和游戏可执行文件（.exe）的完整路径。";
        };
        timer.Tick += OnCaptureTick;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally
        {
            timer.Stop();
            timer.Tick -= OnCaptureTick;
        }

        if (result != ContentDialogResult.Primary || savedPath is null) return null;
        return new GameConfig
        {
            Id = existing?.Id ?? 0,
            GameName = nameBox.Text.Trim(),
            GamePath = savedPath,
            HelperPath = helperBox.Text.Trim(),
            LaunchArgs = argsBox.Text.Trim(),
            AutoDetect = autoDetect.IsChecked == true
        };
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
