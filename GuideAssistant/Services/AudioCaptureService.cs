using NAudio.Wave;
using Serilog;

namespace GuideAssistant.Services;

public interface IAudioCaptureService
{
    event Action<byte[]>? AudioDataAvailable;
    Task StartAsync();
    Task StopAsync();
    CaptureMode ActiveMode { get; }
}

public enum CaptureMode { None, WebView2, SystemLoopback }

public sealed class AudioCaptureService : IAudioCaptureService, IDisposable
{
    private const int ProbeTimeoutMilliseconds = 3000;
    private readonly object _gate = new();
    private CaptureMode _activeMode = CaptureMode.None;
    private bool _isRunning;
    private bool _allowSystemLoopback;
    private bool _disposed;
    private TaskCompletionSource<bool>? _probeTcs;
    private WasapiLoopbackCapture? _loopback;
    private LoopbackPcmConverter? _converter;

    public event Action<byte[]>? AudioDataAvailable;
    public CaptureMode ActiveMode { get { lock (_gate) return _activeMode; } }

    public bool AllowSystemLoopback
    {
        get { lock (_gate) return _allowSystemLoopback; }
        set
        {
            WasapiLoopbackCapture? captureToStop = null;
            lock (_gate)
            {
                if (_disposed || value == _allowSystemLoopback) return;
                _allowSystemLoopback = value;
                if (!value && _activeMode == CaptureMode.SystemLoopback)
                {
                    captureToStop = _loopback;
                    _loopback = null;
                    _converter = null;
                    _activeMode = CaptureMode.None;
                }
            }
            if (captureToStop is not null)
            {
                StopAndDisposeLoopback(captureToStop);
                Log.Information("AudioCapture: system loopback disabled by user");
            }
        }
    }

    public async Task StartAsync()
    {
        TaskCompletionSource<bool> probe;
        bool allowLoopbackAtStart;
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(AudioCaptureService));
            if (_isRunning) return;
            _isRunning = true;
            _activeMode = CaptureMode.None;
            _probeTcs = probe = new(TaskCreationOptions.RunContinuationsAsynchronously);
            allowLoopbackAtStart = _allowSystemLoopback;
        }

        try
        {
            var completed = await Task.WhenAny(probe.Task, Task.Delay(ProbeTimeoutMilliseconds)).ConfigureAwait(false);
            if (completed == probe.Task && probe.Task.Result)
            {
                Log.Information("AudioCapture: WebView2 mode active");
                return;
            }

            WasapiLoopbackCapture? failedCapture = null;
            lock (_gate)
            {
                if (!_isRunning || _disposed || !ReferenceEquals(_probeTcs, probe) || _activeMode != CaptureMode.None)
                    return;
                if (!allowLoopbackAtStart || !_allowSystemLoopback)
                {
                    Log.Information("AudioCapture: no WebView2 audio; system loopback is disabled");
                    return;
                }

                try
                {
                    // Start under the same gate as the permission toggle; a
                    // revoked fallback must not start after the checkbox is cleared.
                    _loopback = new WasapiLoopbackCapture();
                    _converter = new LoopbackPcmConverter(_loopback.WaveFormat);
                    _loopback.DataAvailable += OnLoopbackDataAvailable;
                    _loopback.RecordingStopped += OnLoopbackRecordingStopped;
                    _activeMode = CaptureMode.SystemLoopback;
                    _loopback.StartRecording();
                    Log.Information("AudioCapture: SystemLoopback mode active");
                }
                catch (Exception ex)
                {
                    failedCapture = _loopback;
                    _loopback = null;
                    _converter = null;
                    _activeMode = CaptureMode.None;
                    Log.Warning(ex, "AudioCapture: system loopback could not start");
                }
            }
            if (failedCapture is not null) StopAndDisposeLoopback(failedCapture);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_probeTcs, probe)) _probeTcs = null;
            }
        }
    }

    public Task StopAsync() { StopCore(); return Task.CompletedTask; }

    public void OnWebView2AudioReceived(byte[] pcmData)
    {
        if (pcmData.Length == 0) return;

        byte[]? payload = null;
        TaskCompletionSource<bool>? probe = null;
        WasapiLoopbackCapture? loopbackToStop = null;

        lock (_gate)
        {
            if (!_isRunning || _disposed) return;

            switch (_activeMode)
            {
                case CaptureMode.None:
                    _activeMode = CaptureMode.WebView2;
                    probe = _probeTcs;
                    break;
                case CaptureMode.SystemLoopback:
                    _activeMode = CaptureMode.WebView2;
                    loopbackToStop = _loopback;
                    _loopback = null;
                    _converter = null;
                    break;
                case CaptureMode.WebView2:
                    break;
            }

            payload = new byte[pcmData.Length];
            Buffer.BlockCopy(pcmData, 0, payload, 0, pcmData.Length);
        }

        probe?.TrySetResult(true);
        if (loopbackToStop is not null)
        {
            StopAndDisposeLoopback(loopbackToStop);
            Log.Information("AudioCapture: switched from system loopback to WebView2");
        }

        if (payload is not null)
        {
            AudioDataAvailable?.Invoke(payload);
        }
    }

    private void OnLoopbackDataAvailable(object? sender, WaveInEventArgs e)
    {
        byte[]? payload = null;
        lock (_gate)
        {
            if (!_isRunning || _disposed || _activeMode != CaptureMode.SystemLoopback || !ReferenceEquals(sender, _loopback) || e.BytesRecorded == 0)
            {
                return;
            }

            try
            {
                payload = _converter?.Convert(e.Buffer, e.BytesRecorded);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "AudioCapture: failed to convert device mix format");
                return;
            }
        }

        if (payload is not null)
        {
            AudioDataAvailable?.Invoke(payload);
        }
    }

    private void OnLoopbackRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null) Log.Error(e.Exception, "AudioCapture: system loopback recording stopped with an error");
        lock (_gate)
        {
            if (!ReferenceEquals(sender, _loopback)) return;
            _loopback = null;
            _converter = null;
            if (_activeMode == CaptureMode.SystemLoopback) _activeMode = CaptureMode.None;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        StopCore();
        GC.SuppressFinalize(this);
    }

    private void StopCore()
    {
        WasapiLoopbackCapture? loopback;
        TaskCompletionSource<bool>? probe;

        lock (_gate)
        {
            _isRunning = false;
            _activeMode = CaptureMode.None;
            loopback = _loopback;
            _loopback = null;
            _converter = null;
            probe = _probeTcs;
            _probeTcs = null;
        }

        probe?.TrySetResult(false);
        if (loopback is not null) StopAndDisposeLoopback(loopback);
    }

    private static void StopAndDisposeLoopback(WasapiLoopbackCapture capture)
    {
        try { capture.StopRecording(); }
        catch (Exception ex) { Log.Debug(ex, "AudioCapture: system loopback stop failed"); }

        try { capture.Dispose(); }
        catch (Exception ex) { Log.Debug(ex, "AudioCapture: system loopback dispose failed"); }
    }
}
