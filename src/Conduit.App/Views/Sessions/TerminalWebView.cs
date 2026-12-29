using System.Text.Json;
using System.Windows;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// xterm.js in WebView2, locked down by <see cref="AssetWebView"/>. The page and scripts are embedded resources
/// served under https://conduit.terminal/. Raises its events on the UI thread.
/// </summary>
public sealed class TerminalWebView : IDisposable
{
    public const string Origin = "https://conduit.terminal";

    private readonly AssetWebView _web = new(Origin, "terminal/");
    private readonly TaskCompletionSource<(int Cols, int Rows)> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string _fontFamily;
    private readonly double _fontSize;
    private bool _disposed;

    public TerminalWebView(string fontFamily, double fontSize)
    {
        _fontFamily = fontFamily;
        _fontSize = fontSize;
        _web.Message += OnMessage;
    }

    public FrameworkElement Element => _web.Element;

    public int Columns { get; private set; } = 80;

    public int Rows { get; private set; } = 24;

    /// <summary>Keyboard input / pasted text from the terminal, as typed (UTF-16).</summary>
    public event Action<string>? Input;

    public event Action<int, int>? Resized;

    /// <summary>Loads the page; completes when xterm.js reported its size. Throws when WebView2 is missing.</summary>
    public async Task InitializeAsync()
    {
        await _web.NavigateAsync("terminal.html");
        var size = await _ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Columns = size.Cols;
        Rows = size.Rows;
    }

    /// <summary>Raw bytes from the remote side (xterm.js decodes UTF-8 across chunks itself).</summary>
    public void WriteBytes(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || _disposed) return;
        _web.PostJson(EmbeddedAssets.BytesMessage("out", data));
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

    private void Post(object message) => _web.Post(message);

    private void OnMessage(string type, JsonElement m)
    {
        switch (type)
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

    private static int ReadInt(JsonElement m, string name, int fallback) =>
        m.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) && i is > 0 and < 10_000 ? i : fallback;

    /// <summary>xterm.js theme from the current Conduit theme brushes.</summary>
    private static object Theme()
    {
        return new
        {
            background = AssetWebView.ThemeColor("TerminalColor", "#070A0D"),
            foreground = AssetWebView.ThemeColor("TerminalTextColor", "#C8D0DB"),
            cursor = AssetWebView.ThemeColor("AccentColor", "#3DDBB4"),
            cursorAccent = AssetWebView.ThemeColor("TerminalColor", "#070A0D"),
            selectionBackground = AssetWebView.ThemeColor("SelectionRingColor", "#2C5C52"),
        };
    }
}
