using Microsoft.Web.WebView2.Core;
using Serilog;

namespace GuideAssistant.Services;

public class DomCcProvider : ISubtitleProvider, IDisposable
{
    private readonly CoreWebView2 _coreWebView;
    private string? _lastText;

    public event Action<string>? SubtitleChanged;
    public event Action<string>? DirectionWordDetected;


    public DomCcProvider(CoreWebView2 coreWebView)
    {
        _coreWebView = coreWebView;
    }

    public Task<bool> StartAsync(string url, SubtitleData? data = null)
    {
        _lastText = null;
        _coreWebView.WebMessageReceived += OnCcMessage;
        SetDomCcEnabled(true);
        Log.Information("DomCcProvider started (listening for __gv_cc messages)");
        return Task.FromResult(true);
    }

    public Task StopAsync()
    {
        _coreWebView.WebMessageReceived -= OnCcMessage;
        SetDomCcEnabled(false);
        return Task.CompletedTask;
    }

    private void SetDomCcEnabled(bool enabled)
    {
        try
        {
            _ = _coreWebView.ExecuteScriptAsync(
                enabled
                    ? "window.__gv_setDomCcEnabled && window.__gv_setDomCcEnabled(true);"
                    : "window.__gv_setDomCcEnabled && window.__gv_setDomCcEnabled(false);");
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { Log.Debug(ex, "DomCcProvider: failed to toggle DOM CC observer ({Enabled})", enabled); }
    }

    public void UpdateTime(double currentTime) { }

    private void OnCcMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = e.TryGetWebMessageAsString();
            if (string.IsNullOrEmpty(msg) || !msg.StartsWith("__gv_cc:")) return;

            var text = msg["__gv_cc:".Length..];
            if (string.IsNullOrWhiteSpace(text)) return;

            if (text != _lastText)
            {
                _lastText = text;
                SubtitleChanged?.Invoke(text);
                CheckDirectionWords(text);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "DomCcProvider: failed to process CC message");
        }
    }

    // Emit the whole caption, never an isolated word without map/camera context.
    private void CheckDirectionWords(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            DirectionWordDetected?.Invoke(text);
    }

    public void Dispose()
    {
        try { _coreWebView.WebMessageReceived -= OnCcMessage; }
        catch (ObjectDisposedException) { }
        SetDomCcEnabled(false);
    }
}
