using GuideAssistant.Models;
using GuideAssistant.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Serilog;
using GuideAssistant.Helpers;
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace GuideAssistant.Controls;

public sealed partial class WebViewContainer : UserControl
{
    private static bool _webViewMissingShown;
    private Microsoft.UI.Xaml.Controls.WebView2? _webView;
    private TabManager? _tabManager;

    public CoreWebView2? CurrentCoreWebView2 => _webView?.CoreWebView2;

    public event Action<string>? TitleChanged;
    public event Action<string>? UrlChanged;
    public event Action<bool>? LoadingStateChanged;

    public WebViewContainer()
    {
        InitializeComponent();
    }

    public void Initialize(TabManager tabManager)
    {
        _tabManager = tabManager;
    }

    public void LoadUrl(TabItem tab, string url)
    {
        if (_tabManager == null) return;

        try
        {
            var wv = _tabManager.GetOrCreateWebView(tab, t =>
            {
                var webView2 = new Microsoft.UI.Xaml.Controls.WebView2();
                webView2.Visibility = Visibility.Collapsed;
                WebViewHost.Children.Add(webView2);

                webView2.EnsureCoreWebView2Async().Completed += (s, e) =>
                {
                    if (WebViewHost.Children.Contains(webView2) && webView2.CoreWebView2 != null)
                    {
                        SetupWebView(webView2, t);
                        if (!string.IsNullOrEmpty(t.Url))
                            webView2.CoreWebView2.Navigate(t.Url);
                    }
                };
                return webView2;
            });

            // Hide all WebViews, then show only the active one
            foreach (var child in WebViewHost.Children)
            {
                if (child is Microsoft.UI.Xaml.Controls.WebView2 childWv)
                    childWv.Visibility = Visibility.Collapsed;
            }
            wv.Visibility = Visibility.Visible;
            bool changedTab = !ReferenceEquals(_webView, wv);
            _webView = wv;
            _tabManager.MarkTabActive(tab.Id);
            _tabManager.MarkSuspended(tab.Id, false);
            if (changedTab)
            {
                // Switching tabs does not generate NavigationCompleted on cached pages.
                // Notify the toolbar and subtitle manager of the active context.
                UrlChanged?.Invoke(tab.Url);
                TitleChanged?.Invoke(tab.Title);
                LoadingStateChanged?.Invoke(tab.IsLoading);
            }

            // Initial navigation is handled by EnsureCoreWebView2Async completion.
            if (wv.CoreWebView2 == null)
            {
                // CoreWebView2 not ready yet; update tab URL so completion handler uses it
                tab.Url = url;
            }

            ApplyBackgroundTabLifecycle();
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x800F1000))
        {
            if (!_webViewMissingShown)
            {
                _webViewMissingShown = true;
                Log.Error(ex, "WebView2 runtime not installed");
                _ = DispatcherQueue.TryEnqueue(async () =>
                {
                    var dialog = new ContentDialog
                    {
                        Title = "缺少 WebView2 运行时",
                        Content = "请安装 Microsoft Edge WebView2 运行时后重新启动应用。\n下载地址: https://go.microsoft.com/fwlink/p/?LinkId=2124703",
                        CloseButtonText = "退出",
                        XamlRoot = this.XamlRoot
                    };
                    await dialog.ShowAsync();
                    Application.Current.Exit();
                });
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load URL: {Url}", url);
        }
    }

    private void ApplyBackgroundTabLifecycle()
    {
        if (_tabManager == null) return;

        var decision = TabLifecyclePolicy.Evaluate(
            _tabManager.GetTabSnapshots(), DateTimeOffset.UtcNow,
            TimeSpan.FromMinutes(10), maxWarmBackgroundTabs: 4);

        foreach (var id in decision.TabsToEvict)
            RemoveWebView(id);

        foreach (var id in decision.TabsToSuspend)
        {
            var wv = _tabManager.GetWebView(id);
            if (wv?.CoreWebView2 is { IsDocumentPlayingAudio: false } core)
            {
                _ = core.TrySuspendAsync();
                _tabManager.MarkSuspended(id, true);
            }
        }
    }

    private void SetupWebView(Microsoft.UI.Xaml.Controls.WebView2 wv, TabItem tab)
    {
        var settings = wv.CoreWebView2.Settings;
        settings.IsScriptEnabled = true;
        settings.IsWebMessageEnabled = true;
        settings.AreDefaultScriptDialogsEnabled = true;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;

        // Inject fullscreen hijack script
        _ = wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
            ScriptInjector.DefaultFullscreenHijack);

        // Inject player controls
        var playerScript = @"
window.__gv_player = {
    togglePlay: function() {
        var v = document.querySelector('video') || document.querySelector('bpx-player video');
        if (!v) return 'no video';
        if (v.paused) { v.play(); return 'play'; } else { v.pause(); return 'pause'; }
    },
    fastForward: function(s) {
        var v = document.querySelector('video') || document.querySelector('bpx-player video');
        if (v) v.currentTime = Math.min(v.duration||0, v.currentTime + (s||10));
    },
    fastBackward: function(s) {
        var v = document.querySelector('video') || document.querySelector('bpx-player video');
        if (v) v.currentTime = Math.max(0, v.currentTime - (s||10));
    },
    seekTo: function(s) {
        var v = document.querySelector('video') || document.querySelector('bpx-player video');
        if (v && isFinite(s)) {
            v.currentTime = Math.max(0, Math.min(v.duration || s, s));
            return v.currentTime;
        }
        return null;
    },
    volumeUp: function() {
        var v = document.querySelector('video') || document.querySelector('bpx-player video');
        if (v) v.volume = Math.min(1, v.volume + 0.1);
    },
    volumeDown: function() {
        var v = document.querySelector('video') || document.querySelector('bpx-player video');
        if (v) v.volume = Math.max(0, v.volume - 0.1);
    },
    getTime: function() {
        var v = document.querySelector('video') || document.querySelector('bpx-player video');
        return v ? { current: v.currentTime, duration: v.duration||0, paused: v.paused } : null;
    }
};";
        _ = wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(playerScript);

        // Inject fetch interceptor to capture B站 subtitle data loaded by the player
        var fetchInterceptScript = @"
(function() {
  if (window.__gv_fetchIntercept) return;
  window.__gv_fetchIntercept = true;

  function extractBvid() {
    var m = location.href.match(/bilibili\.com\/video\/([A-Za-z0-9]+)/);
    return m ? m[1] : '';
  }

  function extractPage() {
    try {
      for (var entry of new URLSearchParams(location.search)) {
        if (entry[0].toLowerCase() !== 'p') continue;
        var value = entry[1].trim();
        var page = parseInt(value, 10);
        return /^[+-]?\d+$/.test(value) && page >= 1 && page <= 2147483647 ? page : 1;
      }
    } catch(e) {}
    return 1;
  }

  function sendSubtitle(text, bvid, page) {
    try { chrome.webview.postMessage('__gv_subtitle_json:' + bvid + '|p=' + page + ':' + text); } catch(e) {}
  }

  var origFetch = window.fetch;
  window.fetch = function() {
    var url = arguments[0] && typeof arguments[0] === 'string' ? arguments[0] : (arguments[0] && arguments[0].url ? arguments[0].url : '');
    if (url.indexOf('aisubtitle.hdslb.com') === -1) return origFetch.apply(this, arguments);

    var bvid = extractBvid();
    var page = extractPage();
    return origFetch.apply(this, arguments).then(function(response) {
      try {
        var clone = response.clone();
        clone.text().then(function(text) {
          sendSubtitle(text, bvid, page);
        });
      } catch(e) {}
      return response;
    });
  };

  var origOpen = XMLHttpRequest.prototype.open;
  XMLHttpRequest.prototype.open = function(method, url) {
    this.__gv_url = url;
    return origOpen.apply(this, arguments);
  };
  var origSend = XMLHttpRequest.prototype.send;
  XMLHttpRequest.prototype.send = function() {
    var self = this;
    var url = self.__gv_url || '';
    if (url.indexOf('aisubtitle.hdslb.com') !== -1) {
      var bvid = extractBvid();
      var page = extractPage();
      self.addEventListener('load', function() {
        try { sendSubtitle(self.responseText, bvid, page); } catch(e) {}
      });
    }
    return origSend.apply(this, arguments);
  };
})();";
        _ = wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(fetchInterceptScript);

        // Inject a scoped CC observer that the DOM subtitle provider enables on demand
        var ccScript = @"
(function() {
  if (window.__gv_setDomCcEnabled) return;

  var enabled = false;
  var container = null;
  var observer = null;
  var frame = null;
  var attachTimer = null;
  var lastText = '';
  var textSelector = '.bpx-player-subtitle-panel-text';

  function findContainer(root) {
    var text = root.querySelector(textSelector);
    if (text) return text.closest('.bpx-player-subtitle-wrap, .bpx-player-video-area') || text;
    return root.querySelector('.bpx-player-subtitle-wrap') || root.querySelector('.bpx-player-video-area');
  }

  function resolveContainer() {
    var player = document.querySelector('bpx-player');
    var shadow = player && player.shadowRoot;
    if (shadow && findContainer(shadow)) return shadow;
    return findContainer(document);
  }

  function readCaption() {
    frame = null;
    if (!enabled || document.hidden || !container) return;

    var elements = container.nodeType === Node.ELEMENT_NODE && container.matches(textSelector)
        ? [container]
        : container.querySelectorAll(textSelector);
    var lines = [];
    for (var element of elements) {
      var line = element.textContent.trim();
      if (line) lines.push(line);
    }
    var text = lines.join(' ');
    if (!text || text === lastText) return;

    lastText = text;
    try { chrome.webview.postMessage('__gv_cc:' + text); } catch(e) {}
  }

  function scheduleRead() {
    if (enabled && !document.hidden && frame === null)
      frame = requestAnimationFrame(readCaption);
  }

  function stopAttachTimer() {
    if (attachTimer !== null) clearInterval(attachTimer);
    attachTimer = null;
  }

  function disconnectObserver() {
    if (observer) observer.disconnect();
    observer = null;
    container = null;
  }

  function stopWatching() {
    disconnectObserver();
    if (frame !== null) cancelAnimationFrame(frame);
    frame = null;
    stopAttachTimer();
  }

  function attach() {
    if (!enabled || document.hidden) return;

    var target = resolveContainer();
    if (target !== container) {
      disconnectObserver();
      if (target) {
        container = target;
        observer = new MutationObserver(scheduleRead);
        observer.observe(container, { childList: true, subtree: true, characterData: true });
      }
    }

    if (container) {
      stopAttachTimer();
      scheduleRead();
    } else if (attachTimer === null) {
      attachTimer = setInterval(attach, 1000);
    }
  }

  window.__gv_setDomCcEnabled = function(flag) {
    enabled = !!flag;
    if (enabled) {
      attach();
    } else {
      stopWatching();
      lastText = '';
    }
  };

  window.addEventListener('popstate', attach);
  window.addEventListener('hashchange', attach);
  document.addEventListener('visibilitychange', function() {
    if (!enabled) return;
    if (document.hidden) stopWatching();
    else attach();
  });
})();";
        _ = wv.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(ccScript);

        // Prevent new window popups — navigate in same WebView
        wv.CoreWebView2.NewWindowRequested += (s, e) =>
        {
            e.Handled = true;
            wv.CoreWebView2.Navigate(e.Uri);
        };

        // Set up container attribute for CSS
        wv.DefaultBackgroundColor = Microsoft.UI.Colors.Black;

        // Events
        wv.CoreWebView2.DocumentTitleChanged += (s, e) =>
        {
            var title = wv.CoreWebView2.DocumentTitle;
            tab.Title = string.IsNullOrEmpty(title) ? "新标签页" : title;
            if (wv == _webView)
                TitleChanged?.Invoke(tab.Title);
        };

        wv.CoreWebView2.NavigationStarting += (s, e) =>
        {
            tab.IsLoading = true;
            if (wv == _webView)
            {
                LoadingBar.Visibility = Visibility.Visible;
                LoadingBar.IsIndeterminate = true;
            }
            if (wv == _webView)
                LoadingStateChanged?.Invoke(true);
        };

        wv.CoreWebView2.SourceChanged += (s, e) =>
        {
            if (e.IsNewDocument) return;

            var url = wv.CoreWebView2.Source ?? "";
            var bvid = BilibiliApi.ExtractBvid(url);
            if (bvid == null || bvid != BilibiliApi.ExtractBvid(tab.Url) ||
                BilibiliApi.ExtractPartNumber(url) == BilibiliApi.ExtractPartNumber(tab.Url)) return;

            tab.Url = url;
            if (wv == _webView)
                UrlChanged?.Invoke(url);
        };

        wv.CoreWebView2.NavigationCompleted += (s, e) =>
        {
            tab.IsLoading = false;
            if (wv == _webView)
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
            if (wv == _webView)
                LoadingStateChanged?.Invoke(false);

            tab.CanGoBack = wv.CoreWebView2.CanGoBack;
            tab.CanGoForward = wv.CoreWebView2.CanGoForward;

            // Update the URL after a document navigation
            var sourceUrl = wv.Source?.ToString() ?? "";
            tab.Url = sourceUrl;
            if (wv == _webView)
                UrlChanged?.Invoke(sourceUrl);
        };

        Log.Information("WebView2 initialized for tab: {Id}", tab.Id);
    }

    public async Task SeekVideoAsync(double seconds)
    {
        if (_webView?.CoreWebView2 == null || double.IsNaN(seconds) || double.IsInfinity(seconds)) return;
        var clamped = Math.Max(0, seconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            await _webView.CoreWebView2.ExecuteScriptAsync($"window.__gv_player && window.__gv_player.seekTo({clamped})");
        }
        catch (Exception ex) { Log.Debug(ex, "WebViewContainer: seek failed ({Seconds}s)", seconds); }
    }

    public async Task<string> ExecuteScript(string script)
    {
        if (_webView == null) return "";
        try
        {
            return await _webView.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "ExecuteScript failed");
            return "";
        }
    }

    public void Navigate(string url)
    {
        if (_webView == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return;

        if (_webView.CoreWebView2 != null)
        {
            _webView.CoreWebView2.Navigate(url);
        }
        else
        {
            // CoreWebView2 not ready yet — set Source directly; it queues the navigation
            try
            {
                _webView.Source = uri;
            }
            catch (ObjectDisposedException)
            {
                // WebView2 was closed (e.g., tab closed); recreate for current active tab
                if (_tabManager?.ActiveTab != null)
                {
                    _tabManager.InvalidateWebViewCache(_tabManager.ActiveTab.Id);
                    LoadUrl(_tabManager.ActiveTab, url);
                }
            }
        }
    }

    public void GoBack()
    {
        _webView?.CoreWebView2?.GoBack();
    }

    public void GoForward()
    {
        _webView?.CoreWebView2?.GoForward();
    }

    public void Refresh()
    {
        _webView?.CoreWebView2?.Reload();
    }

    public void RemoveWebView(string tabId)
    {
        var wv = _tabManager?.GetWebView(tabId);
        if (wv != null && WebViewHost.Children.Contains(wv))
        {
            WebViewHost.Children.Remove(wv);
        }
        if (_webView == wv)
            _webView = null;

        _tabManager?.InvalidateWebViewCache(tabId);
    }
}
