using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Conduit.Core.Vnc;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// noVNC in WebView2, locked down by <see cref="AssetWebView"/>. The page has no network access: it gets the server's
/// bytes from us and hands us the bytes for the server. One instance per connection attempt. UI thread only.
/// </summary>
internal sealed class VncWebView : IDisposable
{
    public const string Origin = "https://conduit.vnc";

    /// <summary>Largest clipboard text in either direction (characters here, the page applies the same limit).</summary>
    public const int MaxClipboard = 1024 * 1024;

    private readonly AssetWebView _web = new(Origin, "vnc/");
    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    public VncWebView() => _web.Message += OnMessage;

    public FrameworkElement Element => _web.Element;

    /// <summary>The remote screen is there.</summary>
    public event Action? Connected;

    /// <summary>The VNC session is over; false = because of an error.</summary>
    public event Action<bool>? Disconnected;

    /// <summary>Bytes for the server. The receiver owns the array.</summary>
    public event Action<byte[]>? Sent;

    /// <summary>The page handled this many more bytes from <see cref="Write"/>.</summary>
    public event Action<int>? Acknowledged;

    /// <summary>The server asks for a sign-in; true = with a username.</summary>
    public event Action<bool>? CredentialsNeeded;

    /// <summary>Public key the server presents (RA2). Answer with <see cref="Approve"/> or end the session.</summary>
    public event Action<byte[]>? ServerKeyReceived;

    /// <summary>Sign-in failed, with the server's reason (untrusted text) if it gave one.</summary>
    public event Action<string?>? SecurityFailed;

    /// <summary>Text the server put on its clipboard.</summary>
    public event Action<string>? ClipboardReceived;

    /// <summary>The user pastes. Always answer with <see cref="Paste"/>: the page holds the key until then.</summary>
    public event Action? PasteRequested;

    public event Action? Crashed
    {
        add => _web.Crashed += value;
        remove => _web.Crashed -= value;
    }

    /// <summary>Loads the page and starts noVNC. Throws when WebView2 is missing or the page does not load in time.</summary>
    public async Task InitializeAsync(bool viewOnly, bool scale, string label)
    {
        await _web.NavigateAsync("vnc.html");
        await _loaded.Task.WaitAsync(TimeSpan.FromSeconds(20));
        _web.Post(new { t = "init", viewOnly, scale, label, theme = Theme() });
    }

    /// <summary>Message for <see cref="Write"/>; made on the caller's thread, so the UI thread does not do the encoding.</summary>
    public static string RxMessage(ReadOnlySpan<byte> data) => EmbeddedAssets.BytesMessage("rx", data);

    public void Write(string rxMessage) => _web.PostJson(rxMessage);

    /// <summary>The server closed the connection: noVNC finishes what it has and reports <see cref="Disconnected"/>.</summary>
    public void Close() => _web.Post(new { t = "close" });

    public void Approve() => _web.Post(new { t = "approve" });

    /// <param name="username">Null when the server did not ask for one.</param>
    public void SendCredentials(string? username, string password)
    {
        if (username is null) _web.Post(new { t = "credentials", password });
        else _web.Post(new { t = "credentials", username, password });
    }

    public void SetViewOnly(bool viewOnly) => _web.Post(new { t = "set", viewOnly });

    public void SetScale(bool scale) => _web.Post(new { t = "set", scale });

    /// <param name="text">Null: nothing to share; only the key goes to the server.</param>
    public void Paste(string? text) => _web.Post(new { t = "paste", d = text });

    public void SendCtrlAltDel() => _web.Post(new { t = "cad" });

    public void Focus()
    {
        if (_disposed) return;
        _web.Focus();
        _web.Post(new { t = "focus" });
    }

    public void ApplyTheme() => _web.Post(new { t = "theme", theme = Theme() });

    /// <summary>No events after this. The browser control itself goes later: this can run inside one of its events.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _web.Message -= OnMessage;
        Connected = null;
        Disconnected = null;
        Sent = null;
        Acknowledged = null;
        CredentialsNeeded = null;
        ServerKeyReceived = null;
        SecurityFailed = null;
        ClipboardReceived = null;
        PasteRequested = null;
        _loaded.TrySetCanceled();
        _web.Element.Dispatcher.BeginInvoke(_web.Dispose);
    }

    private void OnMessage(string type, JsonElement m)
    {
        switch (type)
        {
            case "loaded":
                _loaded.TrySetResult();
                break;
            case "tx":
                if (Bytes(m, "d") is { Length: > 0 } data) Sent?.Invoke(data);
                break;
            case "ack":
                if (m.TryGetProperty("n", out var n) && n.TryGetInt32(out var count) && count > 0) Acknowledged?.Invoke(count);
                break;
            case "connected":
                Connected?.Invoke();
                break;
            case "disconnected":
                Disconnected?.Invoke(m.TryGetProperty("clean", out var clean) && clean.ValueKind == JsonValueKind.True);
                break;
            case "needCredentials":
                var username = m.TryGetProperty("types", out var types) && types.EnumerateArray().Any(x => x.GetString() == "username");
                CredentialsNeeded?.Invoke(username);
                break;
            case "verifyServer":
                if (Bytes(m, "key") is { Length: > 0 } key) ServerKeyReceived?.Invoke(key);
                break;
            case "securityFailure":
                SecurityFailed?.Invoke(m.TryGetProperty("reason", out var reason) ? CleanReason(reason.GetString()) : null);
                break;
            case "clipboard":
                if (m.TryGetProperty("d", out var d) && d.GetString() is { Length: > 0 and <= MaxClipboard } text) ClipboardReceived?.Invoke(text);
                break;
            case "paste":
                PasteRequested?.Invoke();
                break;
        }
    }

    private static byte[]? Bytes(JsonElement m, string name) =>
        m.TryGetProperty(name, out var d) && d.TryGetBytesFromBase64(out var bytes) ? bytes : null;

    /// <summary>Same limits as the reasons that come from Conduit.Core: no control characters, at most 300 characters.</summary>
    internal static string? CleanReason(string? reason) => VncException.CleanReason(reason);

    /// <summary>Fingerprint in the format of the known hosts: SHA-256, base64 without padding.</summary>
    internal static string KeyFingerprint(ReadOnlySpan<byte> key) =>
        Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');

    private static object Theme() => new
    {
        background = AssetWebView.ThemeColor("TerminalColor", "#070A0D"),
        thumb = AssetWebView.ThemeColor("Line2Color", "#2A3340"),
        thumbHover = AssetWebView.ThemeColor("MutedColor", "#8B97A7"),
    };
}
