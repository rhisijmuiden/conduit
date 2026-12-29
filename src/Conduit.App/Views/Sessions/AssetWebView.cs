using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// WebView2 that only shows our own embedded page (SSH terminal, VNC screen). Files come from embedded resources
/// under one made-up https origin; every other navigation, new window, permission and download is refused, and
/// messages are only accepted from that origin. Used and raising its events on the UI thread.
/// </summary>
internal sealed class AssetWebView : IDisposable
{
    private static Task<CoreWebView2Environment>? s_environment;

    private readonly WebView2 _web = new();
    private readonly string _origin;
    private readonly string _resourcePrefix;
    private bool _disposed;

    /// <param name="origin">Without trailing slash, e.g. <c>https://conduit.terminal</c>.</param>
    /// <param name="resourcePrefix">With trailing slash, e.g. <c>terminal/</c>.</param>
    public AssetWebView(string origin, string resourcePrefix)
    {
        _origin = origin;
        _resourcePrefix = resourcePrefix;
        _web.DefaultBackgroundColor = System.Drawing.Color.Transparent;
    }

    public FrameworkElement Element => _web;

    /// <summary>A JSON object with a string <c>t</c>, and that <c>t</c>.</summary>
    public event Action<string, JsonElement>? Message;

    /// <summary>The browser or the page's process is gone; the page does not come back.</summary>
    public event Action? Crashed;

    /// <summary>One WebView2 environment (browser process) for all sessions, data under %LocalAppData%\Conduit.
    /// Throws <see cref="WebView2RuntimeNotFoundException"/> when the runtime is not installed.</summary>
    public static Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (s_environment is { IsFaulted: false } existing) return existing;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Conduit", "WebView2");
        return s_environment = CoreWebView2Environment.CreateAsync(null, folder);
    }

    /// <summary>Starts WebView2, locks it down and opens the page. The page itself reports when it is ready.</summary>
    public async Task NavigateAsync(string page)
    {
        var env = await GetEnvironmentAsync();
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;

        var s = core.Settings;
        s.AreDevToolsEnabled = false;
#if DEBUG
        s.AreDevToolsEnabled = true;
#endif
        s.AreDefaultContextMenusEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsBuiltInErrorPageEnabled = false;
        s.IsWebMessageEnabled = true;

        core.AddWebResourceRequestedFilter(_origin + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += (_, e) =>
        {
            if (!IsOwnUri(e.Uri)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.WebMessageReceived += OnWebMessage;
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
                Crashed?.Invoke();
        };

        core.Navigate($"{_origin}/{page}");
    }

    public void Focus() => _web.Focus();

    public void Post(object message) => PostJson(JsonSerializer.Serialize(message));

    public void PostJson(string json)
    {
        if (_disposed || _web.CoreWebView2 is null) return;
        _web.CoreWebView2.PostWebMessageAsJson(json);
    }

    /// <summary>Colour of the current Conduit theme as #RRGGBB.</summary>
    public static string ThemeColor(string key, string fallback) =>
        Application.Current?.TryFindResource(key) is Color c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : fallback;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Message = null;
        Crashed = null;
        _web.Dispose();
    }

    private bool IsOwnUri(string uri) => uri.StartsWith(_origin + "/", StringComparison.OrdinalIgnoreCase);

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed || !IsOwnUri(e.Source)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var m = doc.RootElement;
            if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("t", out var t)) return;
            if (t.GetString() is { } type) Message?.Invoke(type, m);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Malformed message or a busy clipboard: ignore.
        }
    }

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = _web.CoreWebView2.Environment;
        var name = EmbeddedAssets.Resolve(_resourcePrefix, new Uri(e.Request.Uri).AbsolutePath);
        if (name is null)
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        e.Response = env.CreateWebResourceResponse(EmbeddedAssets.Open(name), 200, "OK",
            $"Content-Type: {EmbeddedAssets.ContentType(name)}; charset=utf-8\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
    }
}
