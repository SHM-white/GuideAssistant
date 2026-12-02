using System.Diagnostics;
using System.Runtime.InteropServices;
using GuideAssistant.Data;
using GuideAssistant.Models;
using Serilog;

namespace GuideAssistant.Services;

public class GameDetector : IDisposable
{
    private readonly GameRepository _repo;
    private readonly ProcessLauncher _launcher;
    private Timer? _timer;
    private readonly Dictionary<int, GameConfig> _activeGames = new();
    private readonly object _stateGate = new();
    private List<GameConfig> _configs = new();
    private bool _isRunning;

    /// <summary>
    /// Gets the game name currently in the foreground, or null if no tracked game is active.
    /// </summary>
    public string? CurrentForegroundGameName { get; private set; }
    private GameConfig? _bookmarkGame;

    // Retain the last foreground game while it is running, including when the
    // user gives the toolbar focus to save a bookmark. Hotkeys still use focus.
    public GameConfig? CurrentGuideGame => Volatile.Read(ref _bookmarkGame);
    public int? BookmarkGameConfigId => CurrentGuideGame?.Id;

    // Can arrive on the scanner's timer; UI subscribers dispatch to their window.
    public event Action? GuideGameChanged;

    private void PublishGuideGame(GameConfig? game)
    {
        var previous = Interlocked.Exchange(ref _bookmarkGame, game);
        if (previous?.Id != game?.Id || previous?.GameName != game?.GameName)
            GuideGameChanged?.Invoke();
    }

    /// <summary>
    /// Raised on the process scanner's background timer. Subscribers owning
    /// UI/hotkey state should marshal to the UI DispatcherQueue.
    /// Null means no configured game currently has keyboard focus.
    /// </summary>
    public event Action<GameConfig?>? ForegroundGameChanged;
    private int? _foregroundGameConfigId;

    // Callback when game state changes
    public event Action<GameConfig, bool>? GameStateChanged;

    public GameDetector(GameRepository repo, ProcessLauncher launcher)
    {
        _repo = repo;
        _launcher = launcher;
    }

    public void Start()
    {
        lock (_stateGate)
        {
            if (_isRunning) return;
            ReloadConfigs();
            _isRunning = true;
            _timer = new Timer(CheckForeground, null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
            Log.Information("GameDetector started, monitoring {Count} games", _configs.Count);
        }
    }

    public void Stop()
    {
        lock (_stateGate)
        {
            _isRunning = false;
            _timer?.Dispose();
            _timer = null;
            _launcher.StopAll();
            _activeGames.Clear();
            CurrentForegroundGameName = null;
            if (_foregroundGameConfigId is not null)
            {
                _foregroundGameConfigId = null;
                ForegroundGameChanged?.Invoke(null);
            }
            PublishGuideGame(null);
        }
    }

    public void ReloadConfigs()
    {
        Volatile.Write(ref _configs, _repo.GetAll());
    }

    private void CheckForeground(object? state)
    {
        // Don't stack scans while a previous one is running or race Stop().
        if (!Monitor.TryEnter(_stateGate)) return;
        try
        {
            if (!_isRunning) return;
            // Loss of foreground focus is not a game exit.
            var hwnd = GetForegroundWindow();
            uint foregroundPid = 0;
            if (hwnd != IntPtr.Zero) GetWindowThreadProcessId(hwnd, out foregroundPid);

            var paths = new Dictionary<string, GameConfig>(StringComparer.OrdinalIgnoreCase);
            foreach (var config in Volatile.Read(ref _configs).OrderBy(c => c.Id))
            {
                if (config.AutoDetect && GameExecutablePath.Normalize(config.GamePath) is { } path)
                    paths.TryAdd(path, config);
            }

            GameConfig? focusedGame = null;
            var runningGames = new Dictionary<int, GameConfig>();
            foreach (var name in paths.Keys.Select(Path.GetFileNameWithoutExtension)
                         .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    foreach (var process in Process.GetProcessesByName(name))
                    {
                        using (process)
                        {
                            // Never substitute file names when Windows won't reveal the full path.
                            var path = GameExecutablePath.ReadProcessPath(process.Id);
                            if (path is null || !paths.TryGetValue(path, out var config)) continue;
                            runningGames[config.Id] = config;
                            if ((uint)process.Id == foregroundPid) focusedGame = config;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Game process query failed for {Exe}", name);
                }
            }

            foreach (var stopped in _activeGames.Values.Where(c => !runningGames.ContainsKey(c.Id)).ToArray())
            {
                _activeGames.Remove(stopped.Id);
                _launcher.StopHelper(stopped);
                GameStateChanged?.Invoke(stopped, false);
                Log.Information("Game process exited or tracking was disabled: {Game}", stopped.GameName);
            }
            foreach (var config in runningGames.Values)
            {
                if (!_activeGames.TryAdd(config.Id, config)) continue;
                _launcher.LaunchHelper(config);
                GameStateChanged?.Invoke(config, true);
                Log.Information("Game process started: {Game}", config.GameName);
            }

            CurrentForegroundGameName = focusedGame?.GameName;
            PublishGuideGame(GameGuideScope.Resolve(focusedGame, CurrentGuideGame, runningGames));
            if (_foregroundGameConfigId != focusedGame?.Id)
            {
                _foregroundGameConfigId = focusedGame?.Id;
                ForegroundGameChanged?.Invoke(focusedGame);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "GameDetector check failed");
        }
        finally
        {
            Monitor.Exit(_stateGate);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public void Dispose()
    {
        Stop();
    }
}

public class ProcessLauncher
{
    private readonly Dictionary<int, Process> _activeHelpers = new();

    public void LaunchHelper(GameConfig config)
    {
        if (string.IsNullOrEmpty(config.HelperPath)) return;
        if (_activeHelpers.ContainsKey(config.Id)) return;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = config.HelperPath,
                WorkingDirectory = System.IO.Path.GetDirectoryName(config.HelperPath)
            };
            if (!string.IsNullOrEmpty(config.LaunchArgs))
                psi.Arguments = config.LaunchArgs;

            var proc = Process.Start(psi);
            if (proc != null)
            {
                _activeHelpers[config.Id] = proc;
                Log.Information("Helper launched: {Helper} for {Game}", config.HelperPath, config.GameName);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to launch helper for {Game}", config.GameName);
        }
    }

    public void StopHelper(GameConfig config)
    {
        if (_activeHelpers.TryGetValue(config.Id, out var proc))
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
                proc.Dispose();
                Log.Information("Helper stopped for {Game}", config.GameName);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to stop helper for {Game}", config.GameName);
            }
            _activeHelpers.Remove(config.Id);
        }
    }

    public void StopAll()
    {
        foreach (var kvp in _activeHelpers.ToList())
        {
            try
            {
                if (!kvp.Value.HasExited)
                {
                    kvp.Value.Kill(entireProcessTree: true);
                }
                kvp.Value.Dispose();
            }
            catch { }
        }
        _activeHelpers.Clear();
    }
}
