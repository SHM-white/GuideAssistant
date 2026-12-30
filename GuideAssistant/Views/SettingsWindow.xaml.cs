using System.Runtime.InteropServices;
using System.Text.Json;
using CommunityToolkit.Mvvm.Messaging;
using GuideAssistant.Services;
using GuideAssistant.Data;
using Microsoft.Extensions.DependencyInjection;
using GuideAssistant.ViewModels;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;

namespace GuideAssistant.Views;

public sealed partial class SettingsWindow : Window
{
    private const string LayoutPresetKey = "workspace.layoutPresetId";
    private const double DefaultOpacity = 0.9; // Matches the SettingsViewModel initializer.
    private readonly SettingsViewModel _viewModel;
    private int? _pendingKey;
    private int _pendingModifiers;
    private int? _lastModifierKey;
    private bool _refreshingScopes;
    private readonly GameDetector _gameDetector;
    private readonly GameConfigPage _gamesPage;
    private readonly DataBackupService _backups;
    private readonly DirectionService _directionService;

    public SettingsWindow(SettingsViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _backups = App.Services.GetRequiredService<DataBackupService>();
        _gameDetector = App.Services.GetRequiredService<GameDetector>();
        var settings = App.Services.GetRequiredService<SettingsService>();
        _gamesPage = new GameConfigPage(
            App.Services.GetRequiredService<GameRepository>(),
            _gameDetector,
            App.Services.GetRequiredService<HotkeyConfigManager>(),
            App.Services.GetRequiredService<BookmarkService>(),
            AppWindow.Id,
            () => settings.Get(LayoutPresetKey));
        _gamesPage.GamesChanged += GamesPage_GamesChanged;
        GamesPage.Content = _gamesPage;
        SettingsNav.DataContext = _viewModel;

        SetupWindow();
        _viewModel.HotkeyRowsUpdated += UpdateHotkeyScopeUi;
        RefreshHotkeyScopeOptions();
        _directionService = ActivatorUtilities.GetServiceOrCreateInstance<DirectionService>(App.Services);
        LoadDisplaySettings();
        LoadBackupSettings();
        VersionText.Text = Services.VersionInfo.GetDisplayVersion();

        SettingsNav.SelectedItem = SettingsNav.MenuItems[0];

        // Safety: ensure SuppressAll is cleared when window closes
        Closed += (s, e) =>
        {
            _gamesPage.GamesChanged -= GamesPage_GamesChanged;
            _viewModel.HotkeyRowsUpdated -= UpdateHotkeyScopeUi;
            _viewModel.Dispose();
        };
    }

    private void SetupWindow()
    {
        var titleBar = AppWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveForegroundColor = Colors.Transparent;

        AppWindow.Resize(new Windows.Graphics.SizeInt32 { Width = 660, Height = 600 });
        var presenter = AppWindow.Presenter as OverlappedPresenter;
        if (presenter != null)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
        }
    }

    // ── Navigation ───────────────────────────────────────

    private void SettingsNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item)
        {
            HotkeysPage.Visibility = Visibility.Collapsed;
            GamesPage.Visibility = Visibility.Collapsed;
            DisplayPage.Visibility = Visibility.Collapsed;
            DataPage.Visibility = Visibility.Collapsed;
            AboutPage.Visibility = Visibility.Collapsed;

            switch (item.Tag?.ToString())
            {
                case "hotkeys":
                    HotkeysPage.Visibility = Visibility.Visible;
                    RefreshHotkeyScopeOptions();
                    _viewModel.SelectPageCommand.Execute("hotkeys");
                    break;
                case "games":
                    GamesPage.Visibility = Visibility.Visible;
                    _viewModel.SelectPageCommand.Execute("games");
                    break;
                case "display":
                    DisplayPage.Visibility = Visibility.Visible;
                    _viewModel.SelectPageCommand.Execute("display");
                    break;
                case "data":
                    DataPage.Visibility = Visibility.Visible;
                    _viewModel.SelectPageCommand.Execute("data");
                    break;
                case "about":
                    AboutPage.Visibility = Visibility.Visible;
                    _viewModel.SelectPageCommand.Execute("about");
                    break;
            }
        }
    }

    private void GamesPage_GamesChanged()
    {
        _gameDetector.ReloadConfigs();
        RefreshHotkeyScopeOptions();
    }

    private void RefreshHotkeyScopeOptions()
    {
        _refreshingScopes = true;
        try
        {
            _viewModel.RefreshScopes();
            HotkeyScopeSelector.ItemsSource = _viewModel.HotkeyScopes;
            HotkeyScopeSelector.SelectedItem = _viewModel.HotkeyScopes.FirstOrDefault(
                x => x.GameConfigId == _viewModel.EditingGameConfigId);
        }
        finally
        {
            _refreshingScopes = false;
        }
    }

    private void HotkeyScope_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingScopes) return;
        var item = HotkeyScopeSelector.SelectedItem as HotkeyScopeOption;
        _viewModel.SelectScope(item?.GameConfigId);
    }

    private void ResetGameHotkeys_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ResetSelectedGameProfile();
    }

    private void FilterHotkeys_Click(object sender, RoutedEventArgs e)
    {
        UpdateHotkeyConflictHint();
    }

    private void HotkeySearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_viewModel is not null)
            UpdateHotkeyConflictHint();
    }

    private void HotkeySearchBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && !string.IsNullOrEmpty(HotkeySearchBox.Text))
        {
            HotkeySearchBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void UpdateHotkeyScopeUi()
    {
        ResetGameHotkeysButton.IsEnabled = _viewModel.EditingGameConfigId is not null;
        HotkeyScopeHint.Text = _viewModel.ScopeDescription;
        UpdateHotkeyConflictHint();
    }

    private void UpdateHotkeyConflictHint()
    {
        var query = (HotkeySearchBox?.Text ?? string.Empty).Trim();
        var profile = new Models.HotkeyProfile
        {
            Bindings = _viewModel.HotkeyRows
                .Where(r => !string.IsNullOrWhiteSpace(r.CurrentBinding) && r.CurrentBinding != "未绑定")
                .Select(r => new Models.HotkeyBinding
                {
                    ActionName = r.ActionName,
                    ActionDisplay = r.DisplayName,
                    DisplayText = r.CurrentBinding
                })
                .ToList()
        };

        var advisories = HotkeyConflictAnalyzer.Analyze(profile).Advisories
            .Where(a => a.Code != "EMPTY_BINDING")
            .ToList();
        UpdateHotkeyList(advisories.SelectMany(a => a.Actions), query);
        if (advisories.Count == 0)
        {
            HotkeyConflictBar.IsOpen = false;
            return;
        }

        HotkeyConflictBar.Severity = advisories.Any(a => a.Severity == HotkeyAdvisorySeverity.Critical)
            ? InfoBarSeverity.Error
            : advisories.Any(a => a.Severity == HotkeyAdvisorySeverity.Warning)
                ? InfoBarSeverity.Warning
                : InfoBarSeverity.Informational;

        var actionNames = _viewModel.HotkeyRows.ToDictionary(r => r.ActionName, r => r.DisplayName, StringComparer.Ordinal);
        string Label(string code) => code switch
        {
            "OS_RESERVED" => "系统保留快捷键",
            "DUPLICATE_CHORD" => "同键多操作（允许）",
            "MODIFIER_SHADOWING" => "组合键可能触发单键",
            _ => code
        };

        var details = advisories.Take(4).Select(a =>
        {
            var names = string.Join(" / ", a.Actions.Select(id => actionNames.TryGetValue(id, out var d) ? d : id));
            return $"{Label(a.Code)}：{a.Chord}（{names}）";
        });
        HotkeyConflictBar.Title = $"检测到 {advisories.Count} 条快捷键提示";
        HotkeyConflictBar.Message = string.Join("；", details) + (advisories.Count > 4 ? "；…" : "");
        HotkeyConflictBar.IsOpen = true;
    }

    private void UpdateHotkeyList(IEnumerable<string> conflictingActions, string query)
    {
        bool filterConflictingOrModified = FilterHotkeysCheckBox.IsChecked == true;
        if (!filterConflictingOrModified && string.IsNullOrEmpty(query))
        {
            if (HotkeyList.ItemsSource != _viewModel.HotkeyRows)
                HotkeyList.ItemsSource = _viewModel.HotkeyRows;
            return;
        }

        IEnumerable<HotkeyRow> rows = filterConflictingOrModified
            ? _viewModel.GetConflictingOrModifiedHotkeyRows(conflictingActions)
            : _viewModel.HotkeyRows;

        if (!string.IsNullOrEmpty(query))
        {
            var scopeName = _viewModel.HotkeyScopes
                .FirstOrDefault(scope => scope.GameConfigId == _viewModel.EditingGameConfigId)?.Name;
            if (scopeName?.Contains(query, StringComparison.OrdinalIgnoreCase) != true)
            {
                rows = rows.Where(row =>
                    row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    row.CurrentBinding.Contains(query, StringComparison.OrdinalIgnoreCase));
            }
        }

        var filteredRows = rows as HotkeyRow[] ?? rows.ToArray();
        if (HotkeyList.ItemsSource is not HotkeyRow[] currentRows || !currentRows.SequenceEqual(filteredRows))
            HotkeyList.ItemsSource = filteredRows;
    }

    // ── Hotkeys ──────────────────────────────────────────

    private async void ExportHotkeys_Click(object sender, RoutedEventArgs e)
    {
        ExportHotkeysButton.IsEnabled = ImportHotkeysButton.IsEnabled = false;
        HotkeyProfileStatusBar.IsOpen = false;
        try
        {
            var bindings = _viewModel.GetDisplayedHotkeyBindings();
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedFileName = $"GuideAssistant-热键-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("热键方案", new List<string> { ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;

            var entries = bindings.Select(binding => new HotkeyProfileEntry(
                binding.ActionName, binding.ActionDisplay, binding.VirtualKey, binding.Modifiers, binding.DisplayText));
            var json = JsonSerializer.Serialize(entries, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
            });
            await System.IO.File.WriteAllTextAsync(file.Path, json, new System.Text.UTF8Encoding(false));
            ShowHotkeyProfileStatus(InfoBarSeverity.Success, $"已导出 {bindings.Count} 个动作的热键。文件：{file.Name}");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Hotkey profile export failed");
            ShowHotkeyProfileStatus(InfoBarSeverity.Error, $"导出热键失败：{ex.Message}");
        }
        finally
        {
            ExportHotkeysButton.IsEnabled = ImportHotkeysButton.IsEnabled = true;
        }
    }

    private async void ImportHotkeys_Click(object sender, RoutedEventArgs e)
    {
        var scope = _viewModel.EditingGameConfigId;
        ExportHotkeysButton.IsEnabled = ImportHotkeysButton.IsEnabled = false;
        HotkeyProfileStatusBar.IsOpen = false;
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            var json = await System.IO.File.ReadAllTextAsync(file.Path);
            var entries = JsonSerializer.Deserialize<List<HotkeyProfileEntry?>>(json)
                ?? throw new JsonException("热键方案必须是 JSON 数组。");
            var importedBindings = entries.Select(entry =>
            {
                if (entry is null || string.IsNullOrWhiteSpace(entry.ActionName) ||
                    entry.VirtualKey is not int virtualKey || virtualKey is < 0 or > 0xFF ||
                    entry.Modifiers is not int modifiers || modifiers < 0)
                    throw new JsonException("热键方案包含无效的动作、虚拟键或修饰键。");

                return new Models.HotkeyBinding
                {
                    ActionName = entry.ActionName,
                    ActionDisplay = entry.ActionDisplay ?? string.Empty,
                    VirtualKey = virtualKey,
                    Modifiers = modifiers,
                    DisplayText = entry.DisplayText ?? string.Empty
                };
            }).ToList();

            if (_viewModel.EditingGameConfigId != scope)
            {
                ShowHotkeyProfileStatus(InfoBarSeverity.Warning, "编辑方案已切换，请重新导入热键。");
                return;
            }

            int updatedCount = _viewModel.MergeHotkeyBindings(importedBindings);
            ShowHotkeyProfileStatus(InfoBarSeverity.Success, $"热键方案已合并，更新了 {updatedCount} 个动作。");
        }
        catch (JsonException ex)
        {
            Log.Warning(ex, "Invalid hotkey profile JSON");
            ShowHotkeyProfileStatus(InfoBarSeverity.Error, "热键方案 JSON 无效。请选择通过“导出热键”生成的文件。");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Hotkey profile import failed");
            ShowHotkeyProfileStatus(InfoBarSeverity.Error, $"导入合并失败：{ex.Message}");
        }
        finally
        {
            ExportHotkeysButton.IsEnabled = ImportHotkeysButton.IsEnabled = true;
        }
    }

    private void CopyHotkeysMd_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var markdown = new System.Text.StringBuilder();
            markdown.AppendLine("| 动作 | 快捷键 |");
            markdown.AppendLine("| --- | --- |");
            foreach (var row in _viewModel.HotkeyRows)
            {
                markdown.AppendLine($"| {EscapeMarkdownCell(row.DisplayName)} | {EscapeMarkdownCell(row.CurrentBinding)} |");
            }

            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(markdown.ToString());
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            ShowHotkeyProfileStatus(InfoBarSeverity.Success, "当前热键方案已复制为 Markdown 表格。");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Hotkey profile Markdown copy failed");
            ShowHotkeyProfileStatus(InfoBarSeverity.Error, $"复制热键摘要失败：{ex.Message}");
        }

        static string EscapeMarkdownCell(string? value) => (value ?? string.Empty)
            .Replace("\\", "\\\\")
            .Replace("|", "\\|")
            .Replace("`", "\\`")
            .Replace("\r\n", " ")
            .Replace('\r', ' ')
            .Replace('\n', ' ');
    }

    private void CopyHotkeysCsv_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var csv = new System.Text.StringBuilder("动作,快捷键\r\n");
            foreach (var row in _viewModel.HotkeyRows)
            {
                csv.Append(EscapeCsvCell(row.DisplayName ?? string.Empty))
                    .Append(',')
                    .Append(EscapeCsvCell(row.CurrentBinding ?? string.Empty))
                    .Append("\r\n");
            }

            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(csv.ToString());
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            ShowHotkeyProfileStatus(InfoBarSeverity.Success, "当前热键方案已复制为 CSV。");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Hotkey profile CSV copy failed");
            ShowHotkeyProfileStatus(InfoBarSeverity.Error, $"复制热键摘要失败：{ex.Message}");
        }

        static string EscapeCsvCell(string value)
        {
            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
                return value;

            return $"\"{value.Replace("\"", "\"\"")}\"";
        }
    }

    private void CopyHotkeysJson_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var rows = _viewModel.HotkeyRows.Select(row => new
            {
                DisplayName = row.DisplayName ?? string.Empty,
                CurrentBinding = row.CurrentBinding ?? string.Empty
            });
            var json = JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true });

            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(json);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            ShowHotkeyProfileStatus(InfoBarSeverity.Success, "当前热键方案已复制为 JSON。");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Hotkey profile JSON copy failed");
            ShowHotkeyProfileStatus(InfoBarSeverity.Error, $"复制热键摘要失败：{ex.Message}");
        }
    }

    private void ShowHotkeyProfileStatus(InfoBarSeverity severity, string message)
    {
        HotkeyProfileStatusBar.Severity = severity;
        HotkeyProfileStatusBar.Message = message;
        HotkeyProfileStatusBar.IsOpen = true;
    }

    private sealed record HotkeyProfileEntry(
        string? ActionName, string? ActionDisplay, int? VirtualKey, int? Modifiers, string? DisplayText);

    private async void HotkeyRebind_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not HyperlinkButton btn || btn.DataContext is not HotkeyRow row)
            return;

        _viewModel.StartKeyCaptureCommand.Execute(row);
        KeyCaptureDialog.Title = _viewModel.KeyCaptureTitle;
        _pendingKey = null;
        _pendingModifiers = 0;
        _lastModifierKey = null;

        KeyCaptureDialog.Opened += OnKeyCaptureDialogOpened;
        await KeyCaptureDialog.ShowAsync();
        KeyCaptureDialog.Opened -= OnKeyCaptureDialogOpened;

        if (_pendingKey.HasValue)
            _viewModel.OnKeyCaptured(_pendingKey.Value, _pendingModifiers);
        else
            _viewModel.CancelKeyCapture();
    }

    private void OnKeyCaptureDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        KeyCaptureContent.Focus(FocusState.Keyboard);
    }

    private void OnKeyCaptureKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
            return; // Let ContentDialog handle ESC via its CloseButton

        e.Handled = true;
        var key = (int)e.Key;
        if (HotkeyService.IsModifierKey(key))
        {
            // Release the modifier alone to bind it as a single key.
            _lastModifierKey = key;
            return;
        }

        _pendingKey = key;
        _pendingModifiers = HotkeyService.ReadCurrentModifiers();
        KeyCaptureDialog.Hide();
    }

    private void OnKeyCaptureKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_pendingKey.HasValue || _lastModifierKey != (int)e.Key)
            return;

        e.Handled = true;
        _pendingKey = (int)e.Key;
        _pendingModifiers = 0;
        KeyCaptureDialog.Hide();
    }

    private void HotkeyClear_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is HotkeyRow row)
            _viewModel.ClearHotkeyCommand.Execute(row);
    }

    private void LoadBackupSettings()
    {
        AutoBackupToggle.IsChecked = _backups.AutoBackupEnabled;
        AutoBackupToggle.Checked += (_, _) => _backups.AutoBackupEnabled = true;
        AutoBackupToggle.Unchecked += (_, _) => _backups.AutoBackupEnabled = false;
        BackupPathText.Text = _backups.BackupDirectory;
        UpdatePendingImport();
    }

    private void UpdatePendingImport()
    {
        var pending = _backups.HasPendingImport;
        PendingImportText.Text = pending ? "已有待导入备份，将在退出应用并重新启动后生效。" : "没有待导入备份。";
        CancelImportButton.IsEnabled = pending;
    }

    private void ShowBackupResult(string message, bool error = false)
    {
        ShowBackupResult(error ? InfoBarSeverity.Error : InfoBarSeverity.Success, string.Empty, message);
    }

    private void ShowBackupResult(InfoBarSeverity severity, string title, string message)
    {
        BackupResult.Severity = severity;
        BackupResult.Title = title;
        BackupResult.Message = message;
        BackupResult.IsOpen = true;
        CopyBackupResultButton.IsEnabled = !string.IsNullOrWhiteSpace(BackupResult.Title)
            || !string.IsNullOrWhiteSpace(BackupResult.Message);
    }

    private void AuditBookmarks_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var bookmarks = App.Services.GetRequiredService<BookmarkService>().GetAll();
            var report = BookmarkAuditService.Audit(bookmarks);
            var issueCount = report.Issues.Count;
            var healthyCount = bookmarks.Count - report.Issues.Select(issue => issue.BookmarkId).Distinct().Count();
            var summary = $"收藏夹体检：共 {bookmarks.Count} 条，健康 {healthyCount} 条，问题 {issueCount} 项。";
            if (issueCount > 0)
            {
                var countsByKind = report.Issues.GroupBy(issue => issue.Kind)
                    .Select(group => $"{group.Key} {group.Count()} 项");
                summary += $"分类：{string.Join("、", countsByKind)}。";
            }

            ShowBackupResult(issueCount == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, string.Empty, summary);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Bookmark audit failed");
            ShowBackupResult($"收藏夹体检失败：{ex.Message}", true);
        }
    }

    private void AuditDatabase_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var database = App.Services.GetRequiredService<GuideAssistant.Data.Database>();
            var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = System.IO.Path.Combine(database.DataDirectory, "data.db"),
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly
            };
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString.ToString());
            connection.Open();
            using var transaction = connection.BeginTransaction(deferred: true);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT GLOB 'sqlite_*'";

            var tables = new System.Collections.Generic.List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                    tables.Add(reader.GetString(0));
            }

            var schema = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.IReadOnlySet<string>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var table in tables)
            {
                var columns = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                command.CommandText = $"PRAGMA table_info('{table.Replace("'", "''")}')";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    columns.Add(reader.GetString(1));
                schema.Add(table, columns);
            }

            int? actualVersion = null;
            if (schema.TryGetValue("settings", out var settingsColumns)
                && settingsColumns.Contains("key") && settingsColumns.Contains("value"))
            {
                command.CommandText = "SELECT value FROM settings WHERE key = 'db_version'";
                if (int.TryParse(Convert.ToString(command.ExecuteScalar()), out var version))
                    actualVersion = version;
            }

            var report = DatabaseMigrationValidator.ValidateSchema(schema, actualVersion);
            var versionText = actualVersion?.ToString() ?? "缺失或无效";
            var severity = report.Ok && actualVersion.HasValue ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
            ShowBackupResult(severity, string.Empty,
                $"数据库体检：共 {schema.Count} 张表，当前版本 {versionText}（目标 {report.TargetVersion}），校验发现 {report.Mismatches.Count} 项不匹配。");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Database audit failed");
            ShowBackupResult($"数据库体检失败：{ex.Message}", true);
        }
    }

    private void SetBackupBusy(bool busy)
    {
        ExportDataButton.IsEnabled = ImportDataButton.IsEnabled = !busy;
        ExportBookmarksMdButton.IsEnabled = !busy;
        ValidateBackupButton.IsEnabled = !busy;
        CancelImportButton.IsEnabled = !busy && _backups.HasPendingImport;
    }

    private async void ExportData_Click(object sender, RoutedEventArgs e)
    {
        SetBackupBusy(true);
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedFileName = $"GuideAssistant-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("GuideAssistant 备份", new List<string> { ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            WeakReferenceMessenger.Default.Send(new SaveWindowStatesMessage());
            await Task.Run(() => _backups.Export(file.Path));
            ShowBackupResult($"备份已导出：{file.Path}");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Export failed");
            ShowBackupResult($"导出失败：{ex.Message}", true);
        }
        finally { SetBackupBusy(false); }
    }

    private void OpenBackupDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = _backups.BackupDirectory;
            System.IO.Directory.CreateDirectory(dir);
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to open backup directory");
            ShowBackupResult($"打开备份目录失败：{ex.Message}", true);
        }
    }

    private void CopyBackupDirPath_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(_backups.BackupDirectory);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            ShowBackupResult("已复制备份目录路径。");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to copy backup directory path");
            ShowBackupResult("复制备份目录路径失败，请重试。", true);
        }
    }

    private void CopyBackupResult_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var title = BackupResult.Title?.Trim();
            var message = BackupResult.Message?.Trim();
            var text = $"{title}\r\n{message}".Trim();
            if (text.Length == 0) return;

            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to copy backup result");
        }
    }

    private async void ValidateBackup_Click(object sender, RoutedEventArgs e)
    {
        SetBackupBusy(true);
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;

            var snapshot = await Task.Run(() => _backups.ValidateSnapshot(file.Path));
            var totalRows = snapshot.Tables.Values.Sum(table => (long)table.Rows.Count);
            ShowBackupResult($"备份包校验通过。格式 {snapshot.Format}，版本 {snapshot.Version}，" +
                $"创建时间 {snapshot.CreatedAt:yyyy-MM-dd HH:mm:ss zzz}，共 {snapshot.Tables.Count} 张表、{totalRows} 行数据。");
        }
        catch (System.Text.Json.JsonException ex)
        {
            Log.Warning(ex, "Backup validation failed");
            ShowBackupResult("备份包校验失败。文件不是有效的备份 JSON，请选择 GuideAssistant 导出的备份。", true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Backup validation failed");
            ShowBackupResult($"备份包校验失败：{ex.Message}", true);
        }
        finally { SetBackupBusy(false); }
    }

    private async void ExportBookmarksMarkdown_Click(object sender, RoutedEventArgs e)
    {
        SetBackupBusy(true);
        BackupResult.IsOpen = false;
        try
        {
            var bookmarkService = App.Services.GetRequiredService<BookmarkService>();
            var bookmarks = bookmarkService.GetAll();
            var folderNames = bookmarkService.GetAllFolders().ToDictionary(folder => folder.Id, folder => folder.Name);
            var groups = bookmarks.GroupBy(bookmark =>
            {
                var folder = bookmark.FolderId is int folderId && folderNames.TryGetValue(folderId, out var name)
                    ? name?.Trim()
                    : null;
                var game = bookmark.GameName?.Trim();
                return (Folder: string.IsNullOrEmpty(folder) ? null : folder,
                        Game: string.IsNullOrEmpty(game) ? null : game);
            });

            var markdown = new System.Text.StringBuilder().AppendLine("# 收藏夹");
            foreach (var group in groups.OrderBy(group => group.Key is (null, null)))
            {
                var heading = group.Key switch
                {
                    (string folder, string game) => $"{folder} / {game}",
                    (string folder, _) => folder,
                    (_, string game) => game,
                    _ => "未分组"
                };
                markdown.AppendLine().AppendLine($"## {EscapeMarkdownText(heading)}").AppendLine();
                foreach (var bookmark in group)
                {
                    var title = EscapeMarkdownText(string.IsNullOrWhiteSpace(bookmark.Title) ? bookmark.Url : bookmark.Title);
                    var url = System.Text.RegularExpressions.Regex.Replace(bookmark.Url?.Trim() ?? "", @"[\s\\()<>&]", match =>
                        char.IsWhiteSpace(match.Value[0]) ? Uri.EscapeDataString(match.Value) : "\\" + match.Value);
                    markdown.Append($"- [ ] [{title}]({url})");
                    if (bookmark.IsFavorite) markdown.Append(" ★");
                    if (!string.IsNullOrWhiteSpace(bookmark.Tags)) markdown.Append($" · 标签：{EscapeMarkdownText(bookmark.Tags)}");
                    if (!string.IsNullOrWhiteSpace(bookmark.Notes)) markdown.Append($" · 备注：{EscapeMarkdownText(bookmark.Notes)}");
                    markdown.AppendLine();
                }
            }

            var picker = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedFileName = $"GuideAssistant-收藏夹-{DateTime.Now:yyyyMMdd-HHmmss}"
            };
            picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;

            await System.IO.File.WriteAllTextAsync(file.Path, markdown.ToString(), new System.Text.UTF8Encoding(false));
            ShowBackupResult($"已导出 {bookmarks.Count} 条收藏到 {file.Name}。");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Bookmark Markdown export failed");
            ShowBackupResult($"导出收藏夹失败：{ex.Message}", true);
        }
        finally { SetBackupBusy(false); }

        static string EscapeMarkdownText(string? text)
        {
            var singleLine = System.Text.RegularExpressions.Regex.Replace(text?.Trim() ?? "", @"\s*[\r\n]+\s*", " ");
            return System.Text.RegularExpressions.Regex.Replace(singleLine, @"[\\\[\]*_`<>&#~]", match => "\\" + match.Value);
        }
    }

    private async void ImportData_Click(object sender, RoutedEventArgs e)
    {
        SetBackupBusy(true);
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            var confirmation = new ContentDialog
            {
                Title = "导入备份？",
                Content = $"文件：{file.Name}\n\n下次启动时，收藏、游戏配置、快捷键和设置将被此备份替换（不会合并）。当前数据会先自动备份。\n\n备份中的游戏检测和辅助器启动配置也会恢复，请只导入你信任的备份。",
                PrimaryButtonText = "下次启动时导入", CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close, XamlRoot = SettingsNav.XamlRoot
            };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
            await Task.Run(() => _backups.PrepareImport(file.Path));
            UpdatePendingImport();
            ShowBackupResult("备份已就绪。请退出应用并重新启动以完成导入；本次运行继续使用原有数据。");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Import preparation failed");
            ShowBackupResult($"无法导入：{ex.Message}", true);
        }
        finally { SetBackupBusy(false); }
    }

    private void CancelImport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _backups.CancelImport();
            UpdatePendingImport();
            ShowBackupResult("已取消待导入备份，现有数据保持不变。");
        }
        catch (Exception ex) { ShowBackupResult($"取消失败：{ex.Message}", true); }
    }

    private async void OpenBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(_backups.BackupDirectory);
            var folder = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(_backups.BackupDirectory);
            if (!await Windows.System.Launcher.LaunchFolderAsync(folder))
                ShowBackupResult("无法打开备份文件夹，请使用下方路径手动打开。", true);
        }
        catch (Exception ex) { ShowBackupResult($"无法打开备份文件夹：{ex.Message}", true); }
    }

    private enum DiagnosticsFormat
    {
        PlainText,
        Markdown,
        Json
    }

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
        => CopyDiagnostics(DiagnosticsFormat.PlainText);

    private void CopyDiagnosticsMd_Click(object sender, RoutedEventArgs e)
        => CopyDiagnostics(DiagnosticsFormat.Markdown);

    private void CopyDiagnosticsJson_Click(object sender, RoutedEventArgs e)
        => CopyDiagnostics(DiagnosticsFormat.Json);

    private void CopyDiagnostics(DiagnosticsFormat format)
    {
        try
        {
            var diagnostics = new
            {
                appName = typeof(VersionInfo).Assembly.GetName().Name ?? "GuideAssistant",
                version = VersionText.Text,
                osVersion = Environment.OSVersion.ToString(),
                osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
                frameworkDescription = RuntimeInformation.FrameworkDescription,
                dataDirectory = App.Services.GetRequiredService<GuideAssistant.Data.Database>().DataDirectory,
                backupDirectory = _backups.BackupDirectory,
                bookmarkCount = App.Services.GetRequiredService<BookmarkService>().GetAll().Count,
                hotkeyCount = _viewModel.HotkeyRows.Count(
                    row => !string.IsNullOrWhiteSpace(row.CurrentBinding) && row.CurrentBinding != "未绑定"),
                gameConfigCount = _viewModel.HotkeyScopes.Count(scope => scope.GameConfigId is not null),
                activeLexiconProfileId = _directionService.ActiveLexiconProfileId ?? "默认"
            };

            string clipboardText;
            if (format == DiagnosticsFormat.Json)
            {
                clipboardText = JsonSerializer.Serialize(diagnostics, new JsonSerializerOptions { WriteIndented = true });
            }
            else
            {
                var plainText = string.Join(Environment.NewLine,
                    $"{diagnostics.appName} 版本：{diagnostics.version}",
                    $"操作系统：{diagnostics.osVersion}（{diagnostics.osArchitecture}）",
                    $".NET 运行时：{diagnostics.frameworkDescription}",
                    $"数据目录：{diagnostics.dataDirectory}",
                    $"备份目录：{diagnostics.backupDirectory}",
                    $"收藏条目数：{diagnostics.bookmarkCount}",
                    $"热键数（当前方案）：{diagnostics.hotkeyCount}",
                    $"游戏配置数：{diagnostics.gameConfigCount}",
                    $"方向词库配置 ID：{diagnostics.activeLexiconProfileId}");

                clipboardText = format == DiagnosticsFormat.Markdown
                    ? $"```text{Environment.NewLine}{plainText}{Environment.NewLine}```"
                    : plainText;
            }

            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(clipboardText);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            AboutCopyStatus.Text = "已复制";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to copy diagnostics");
            AboutCopyStatus.Text = "复制失败，请重试";
        }
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = ResolveDataDirectoryPath();
            System.IO.Directory.CreateDirectory(dir);
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
            AboutCopyStatus.Text = string.Empty;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to open data directory");
            AboutCopyStatus.Text = "打开数据目录失败";
        }
    }

    private void CopyDataDirPath_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(ResolveDataDirectoryPath());
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            AboutCopyStatus.Text = "已复制";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to copy data directory path");
            AboutCopyStatus.Text = "复制失败，请重试";
        }
    }

    private string ResolveDataDirectoryPath()
    {
        var backupDir = System.IO.Path.TrimEndingDirectorySeparator(_backups.BackupDirectory);
        return System.IO.Directory.GetParent(backupDir)?.FullName
            ?? throw new InvalidOperationException("找不到数据目录。");
    }

    // ── Display ──────────────────────────────────────────

    private void ResetDisplay_Click(object sender, RoutedEventArgs e)
        => OpacitySlider.Value = DefaultOpacity;

    private async void CopyDisplaySummary_Click(object sender, RoutedEventArgs e)
    {
        string message;
        try
        {
            var lexicon = (DirectionLexiconCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "未选择";
            var markdown = string.Join(Environment.NewLine,
                "## 显示配置",
                "",
                $"- 字幕覆盖窗口：{(SubtitleToggle.IsChecked == true ? "启用" : "关闭")}",
                $"- 小地图覆盖窗口：{(MinimapToggle.IsChecked == true ? "启用" : "关闭")}",
                $"- 小地图文字过滤：{(MinimapFilterToggle.IsChecked == true ? "启用" : "关闭")}",
                $"- 方位词词库：{lexicon}",
                $"- 透明度：{OpacitySlider.Value * 100:0}%");

            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(markdown);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
            message = "显示配置已复制到剪贴板。";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to copy display settings summary");
            message = "复制显示配置失败，请重试。";
        }

        var dialog = new ContentDialog
        {
            Title = "复制显示配置",
            Content = message,
            CloseButtonText = "确定",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Content.XamlRoot
        };
        await dialog.ShowAsync();
    }

    private void LoadDisplaySettings()
    {
        SubtitleToggle.IsChecked = _viewModel.IsSubtitleEnabled;
        MinimapToggle.IsChecked = _viewModel.IsMiniMapEnabled;
        MinimapFilterToggle.IsChecked = _viewModel.IsMinimapFilterEnabled;

        SubtitleToggle.Checked += (s, e) => _viewModel.IsSubtitleEnabled = true;
        SubtitleToggle.Unchecked += (s, e) => _viewModel.IsSubtitleEnabled = false;
        MinimapToggle.Checked += (s, e) => _viewModel.IsMiniMapEnabled = true;
        MinimapToggle.Unchecked += (s, e) => _viewModel.IsMiniMapEnabled = false;
        MinimapFilterToggle.Checked += (s, e) => _viewModel.IsMinimapFilterEnabled = true;
        MinimapFilterToggle.Unchecked += (s, e) => _viewModel.IsMinimapFilterEnabled = false;

        OpacitySlider.Value = _viewModel.Opacity;
        OpacityLabel.Text = _viewModel.OpacityLabel;
        OpacitySlider.ValueChanged += (s, e) =>
        {
            _viewModel.Opacity = e.NewValue;
            OpacityLabel.Text = _viewModel.OpacityLabel;
        };

        var settings = App.Services.GetRequiredService<SettingsService>();
        const string lexiconProfileKey = "direction.lexiconProfileId";
        var savedLexiconProfile = GameDirectionLexicon.FindProfile(settings.Get(lexiconProfileKey));
        DirectionLexiconCombo.SelectedIndex = 0;

        foreach (var profile in GameDirectionLexicon.GetBuiltInProfiles())
        {
            var option = new ComboBoxItem { Content = profile.DisplayName, Tag = profile.GameId };
            DirectionLexiconCombo.Items.Add(option);
            if (profile.GameId == savedLexiconProfile?.GameId)
                DirectionLexiconCombo.SelectedItem = option;
        }

        _directionService.ActiveLexiconProfileId = savedLexiconProfile?.GameId;
        DirectionLexiconCombo.SelectionChanged += (_, _) =>
        {
            if (DirectionLexiconCombo.SelectedItem is not ComboBoxItem option)
                return;

            var profileId = option.Tag as string ?? "";
            _directionService.ActiveLexiconProfileId = profileId.Length == 0 ? null : profileId;
            settings.Set(lexiconProfileKey, profileId);
        };

        var presets = WorkspaceLayoutService.GetBuiltInPresets();
        var savedPresetId = settings.Get(LayoutPresetKey);
        LayoutPresetBox.DisplayMemberPath = nameof(WorkspaceLayoutProfile.DisplayName);
        LayoutPresetBox.ItemsSource = presets;
        LayoutPresetBox.SelectedItem = presets.FirstOrDefault(preset => preset.PresetId == savedPresetId)
            ?? presets.FirstOrDefault();
        SaveLayoutPresetButton.IsEnabled = LayoutPresetBox.SelectedItem is WorkspaceLayoutProfile;

        LayoutPresetBox.SelectionChanged += (_, _) =>
        {
            SaveLayoutPresetButton.IsEnabled = LayoutPresetBox.SelectedItem is WorkspaceLayoutProfile;
            LayoutPresetStatus.Text = "";
        };
        SaveLayoutPresetButton.Click += (_, _) =>
        {
            if (LayoutPresetBox.SelectedItem is WorkspaceLayoutProfile preset)
            {
                settings.Set(LayoutPresetKey, preset.PresetId);
                LayoutPresetStatus.Text = $"已保存预设偏好：{preset.DisplayName}";
            }
        };
    }
}
