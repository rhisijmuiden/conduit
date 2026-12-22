using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// xterm.js in WebView2. The page and scripts are embedded resources served under https://conduit.terminal/;
/// every other navigation, new window, permission and download is refused. Messages are only accepted from
/// that origin. Raises its events on the UI thread.
/// </summary>
public sealed class TerminalWebView : IDisposable
{
    public const string Origin = "https://conduit.terminal";
    private const string ResourcePrefix = "terminal/";

    private static Task<CoreWebView2Environment>? s_environment;

    private readonly WebView2 _web = new();
    private readonly TaskCompletionSource<(int Cols, int Rows)> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _fontFamily;
    private readonly double _fontSize;
    private bool _disposed;

    public TerminalWebView(string fontFamily, double fontSize)
    {
        _fontFamily = fontFamily;
        _fontSize = fontSize;
        _web.DefaultBackgroundColor = System.Drawing.Color.Transparent;
    }

    public FrameworkElement Element => _web;

    public int Columns { get; private set; } = 80;

    public int Rows { get; private set; } = 24;

    /// <summary>Keyboard input / pasted text from the terminal, as typed (UTF-16).</summary>
    public event Action<string>? Input;

    public event Action<int, int>? Resized;

    /// <summary>Loads the page; completes when xterm.js reported its size. Throws when WebView2 is missing.</summary>
    public async Task InitializeAsync()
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

        core.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.WebMessageReceived += OnWebMessage;

        core.Navigate(Origin + "/terminal.html");
        var size = await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Columns = size.Cols;
        Rows = size.Rows;
    }

    /// <summary>Raw bytes from the remote side (xterm.js decodes UTF-8 across chunks itself).</summary>
    public void WriteBytes(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || _disposed || _web.CoreWebView2 is null) return;
        _web.CoreWebView2.PostWebMessageAsJson(OutputMessage(data));
    }

    /// <summary>
    /// <c>{"t":"out","d":"&lt;base64&gt;"}</c> written in one string allocation (base64 needs no JSON escaping).
    /// Hot path under heavy output; the reflection serializer of <see cref="Post"/> cost ~3x more per batch.
    /// </summary>
    internal static string OutputMessage(ReadOnlySpan<byte> data)
    {
        const string prefix = "{\"t\":\"out\",\"d\":\"";
        const string suffix = "\"}";
        var base64Length = checked((data.Length + 2) / 3 * 4);
        return string.Create(prefix.Length + base64Length + suffix.Length, data, static (chars, bytes) =>
        {
            prefix.CopyTo(chars);
            Convert.TryToBase64Chars(bytes, chars[prefix.Length..], out var written);
            suffix.CopyTo(chars[(prefix.Length + written)..]);
        });
    }

    /// <summary>Local text (status lines). May contain ANSI escapes.</summary>
    public void WriteText(string text) => Post(new { t = "text", d = text });

    public void Paste(string text) => Post(new { t = "paste", d = text });

    public void Focus()
    {
        _web.Focus();
        Post(new { t = "focus" });
    }

    public void ApplyTheme() => Post(new { t = "theme", theme = Theme() });

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Input = null;
        Resized = null;
        _ready.TrySetCanceled();
        _web.Dispose();
    }

    private void Post(object message)
    {
        if (_disposed || _web.CoreWebView2 is null) return;
        _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var m = doc.RootElement;
            if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("t", out var t)) return;
            switch (t.GetString())
            {
                case "loaded":
                    Post(new { t = "init", fontFamily = _fontFamily, fontSize = _fontSize, theme = Theme() });
                    break;
                case "ready":
                    _ready.TrySetResult((ReadInt(m, "cols", 80), ReadInt(m, "rows", 24)));
                    break;
                case "in":
                    if (m.TryGetProperty("d", out var d) && d.GetString() is { Length: > 0 } input) Input?.Invoke(input);
                    break;
                case "resize":
                    Columns = ReadInt(m, "cols", Columns);
                    Rows = ReadInt(m, "rows", Rows);
                    Resized?.Invoke(Columns, Rows);
                    break;
                case "copy":
                    if (m.TryGetProperty("d", out var sel) && sel.GetString() is { Length: > 0 } text) Clipboard.SetText(text);
                    break;
                case "paste":
                    if (Clipboard.ContainsText()) Paste(Clipboard.GetText());
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Malformed message or a busy clipboard: ignore.
        }
    }

    private static int ReadInt(JsonElement m, string name, int fallback) =>
        m.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) && i is > 0 and < 10_000 ? i : fallback;

    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        var stream = path.Length > 0 && !path.Contains('/')
            ? typeof(TerminalWebView).Assembly.GetManifestResourceStream(ResourcePrefix + path)
            : null;
        var env = _web.CoreWebView2.Environment;
        if (stream is null)
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        var type = Path.GetExtension(path) switch
        {
            ".html" => "text/html",
            ".js" => "text/javascript",
            ".css" => "text/css",
            _ => "application/octet-stream",
        };
        e.Response = env.CreateWebResourceResponse(stream, 200, "OK",
            $"Content-Type: {type}; charset=utf-8\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
    }

    /// <summary>xterm.js theme from the current Conduit theme brushes.</summary>
    private static object Theme()
    {
        static string Hex(string key, string fallback) =>
            Application.Current?.TryFindResource(key) is Color c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : fallback;

        return new
        {
            background = Hex("TerminalColor", "#070A0D"),
            foreground = Hex("TerminalTextColor", "#C8D0DB"),
            cursor = Hex("AccentColor", "#3DDBB4"),
            cursorAccent = Hex("TerminalColor", "#070A0D"),
            selectionBackground = Hex("SelectionRingColor", "#2C5C52"),
        };
    }

    /// <summary>One WebView2 environment (browser process) for all terminals, data under %LocalAppData%\Conduit.</summary>
    private static Task<CoreWebView2Environment> GetEnvironmentAsync()
    {
        if (s_environment is { IsFaulted: false } existing) return existing;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Conduit", "WebView2");
        return s_environment = CoreWebView2Environment.CreateAsync(null, folder);
    }
}
