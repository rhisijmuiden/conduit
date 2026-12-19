using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Media;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Model;
using Microsoft.Web.WebView2.Core;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Messages.Transport;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// SSH host: SSH.NET shell (xterm-256color) rendered by xterm.js in WebView2 (<see cref="TerminalWebView"/>).
/// Password (+ keyboard-interactive) or private key (+ passphrase) auth, host key check against the document's
/// known hosts. Status lines are written into the terminal so the scrollback stays visible after a disconnect;
/// Enter reconnects.
/// </summary>
public sealed class SshSessionView : SessionViewBase
{
    private readonly IHostKeyStore _hostKeys;
    private TerminalWebView? _terminal;
    private bool _terminalFailed;
    private SshClient? _client;
    private ShellStream? _shell;
    private List<IDisposable> _authResources = [];
    private CancellationTokenSource? _readCts;

    public SshSessionView(SessionConnectRequest request, IHostKeyStore hostKeys) : base(request, "Icon.Terminal")
    {
        _hostKeys = hostKeys;
        ThemeService.ThemeChanged += OnThemeChanged;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && State == SessionState.Connected) _terminal?.Focus();
        };
    }

    // The terminal keeps its scrollback visible after disconnect; the overlay only shows before the
    // terminal exists or when it could not be created (no WebView2 runtime).
    protected override bool IsContentVisible(SessionState state) =>
        _terminal is not null && !_terminalFailed && state != SessionState.Idle;

    protected override bool CanReconnect => !_terminalFailed;

    protected override async Task ConnectCoreAsync(SessionConnectRequest request, CancellationToken ct)
    {
        await EnsureTerminalAsync();
        var terminal = _terminal!;
        CloseConnection();

        var conn = request.Connection;
        var target = $"{conn.Address}:{conn.Port}";
        terminal.WriteText($"\r\n\x1b[90m{Loc.Format("Ssh_ConnectingTo", target)}\x1b[0m\r\n");

        var cred = request.Credential;
        if (string.IsNullOrWhiteSpace(cred?.Username))
        {
            FailInTerminal(Loc.Get("Ssh_NoUsername"));
            return;
        }

        ConnectionInfo info;
        try
        {
            info = new ConnectionInfo(conn.Address, conn.Port, cred.Username, BuildAuthMethods(cred))
            {
                Timeout = TimeSpan.FromSeconds(20),
            };
        }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or ArgumentException or IOException)
        {
            FailInTerminal(Loc.Format("Ssh_KeyInvalid", ex.Message));
            return;
        }

        var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        client.HostKeyReceived += (_, e) => e.CanTrust = VerifyHostKey(conn.Address, conn.Port, e);
        client.ErrorOccurred += (_, e) => Dispatcher.BeginInvoke(() => OnConnectionLost(e.Exception));
        _client = client;

        try
        {
            // SSH.NET raises HostKeyReceived on its own thread; keep the UI thread free for the prompt.
            await Task.Run(() => client.ConnectAsync(ct), ct);
            ct.ThrowIfCancellationRequested();
            _shell = client.CreateShellStream("xterm-256color", (uint)terminal.Columns, (uint)terminal.Rows, 0, 0, 64 * 1024);
        }
        catch (SshConnectionException ex) when (ex.DisconnectReason == DisconnectReason.HostKeyNotVerifiable)
        {
            CloseConnection();
            FailInTerminal(Loc.Get("Ssh_HostKeyRejected"));
            return;
        }
        catch (Exception ex) when (ex is SshException or SocketException or IOException or TimeoutException or ProxyException)
        {
            CloseConnection();
            FailInTerminal(DescribeError(ex));
            return;
        }

        _readCts = new CancellationTokenSource();
        _ = ReadLoopAsync(_shell, _readCts.Token);
        SetState(SessionState.Connected);
        terminal.Focus();
    }

    protected override void DisconnectCore() => CloseConnection();

    protected override void DisposeCore()
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        CloseConnection();
        _terminal?.Dispose();
        _terminal = null;
    }

    protected override string DescribeError(Exception ex) => ex switch
    {
        SshAuthenticationException => Loc.Get("Ssh_AuthFailed"),
        SocketException se => Loc.Format("Session_ErrorReason", se.Message),
        SshOperationTimeoutException or TimeoutException => Loc.Get("Ssh_Timeout"),
        TerminalUnavailableException { InnerException: WebView2RuntimeNotFoundException } => Loc.Get("Ssh_WebViewMissing"),
        TerminalUnavailableException t => Loc.Format("Ssh_TerminalFailed", t.InnerException?.Message ?? t.Message),
        _ => Loc.Format("Session_ErrorReason", ex.Message),
    };

    private async Task EnsureTerminalAsync()
    {
        if (_terminal is not null) return;
        var opts = Request.Connection.Host.Ssh;
        var terminal = new TerminalWebView(CssFontFamily(opts.TerminalFont), opts.FontSize is > 4 and < 72 ? opts.FontSize : 13);
        terminal.Input += OnTerminalInput;
        terminal.Resized += (cols, rows) => _shell?.ChangeWindowSize((uint)cols, (uint)rows, 0, 0);
        _terminal = terminal;
        SessionContent = terminal.Element;
        Render();
        try
        {
            await terminal.InitializeAsync();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or TimeoutException or System.Runtime.InteropServices.COMException)
        {
            _terminalFailed = true;
            throw new TerminalUnavailableException(ex);
        }
    }

    private void OnTerminalInput(string data)
    {
        if (State == SessionState.Connected && _shell is { } shell)
        {
            try
            {
                var bytes = Encoding.UTF8.GetBytes(data);
                shell.Write(bytes, 0, bytes.Length);
                shell.Flush();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SshException or IOException)
            {
                OnConnectionLost(ex);
            }
        }
        else if (State is SessionState.Disconnected or SessionState.Failed && data == "\r")
        {
            _ = ConnectAsync(Request);
        }
    }

    private async Task ReadLoopAsync(ShellStream shell, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await shell.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n <= 0) break;
                // TODO(DevPiet): one UI dispatch + web message per chunk; coalesce under heavy output (e.g. cat of a big file).
                var chunk = buffer.AsSpan(0, n).ToArray();
                _ = Dispatcher.BeginInvoke(() => _terminal?.WriteBytes(chunk));
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SshException or IOException)
        {
            // Treated as end of session below.
        }
        if (!ct.IsCancellationRequested) _ = Dispatcher.BeginInvoke(() => OnConnectionLost(null));
    }

    /// <summary>Remote closed the shell or the connection dropped. UI thread.</summary>
    private void OnConnectionLost(Exception? error)
    {
        if (IsDisposed || State != SessionState.Connected) return;
        CloseConnection();
        if (error is null)
        {
            _terminal?.WriteText($"\r\n\x1b[90m{Loc.Get("Ssh_Ended")}\x1b[0m\r\n");
            SetState(SessionState.Disconnected);
        }
        else
        {
            FailInTerminal(DescribeError(error));
        }
    }

    private void FailInTerminal(string message)
    {
        _terminal?.WriteText($"\r\n\x1b[31m{message}\x1b[0m\r\n\x1b[90m{Loc.Get("Ssh_PressEnter")}\x1b[0m\r\n");
        Fail(message);
    }

    /// <summary>Called on an SSH.NET thread. Blocks it while the user decides.</summary>
    private bool VerifyHostKey(string host, int port, HostKeyEventArgs e)
    {
        var keyType = e.HostKeyName;
        var fingerprint = e.FingerPrintSHA256;
        return Dispatcher.Invoke(() =>
        {
            var status = _hostKeys.Check(host, port, keyType, fingerprint, out var stored);
            if (status == HostKeyStatus.Trusted) return true;
            if (IsDisposed) return false;

            var owner = Application.Current?.MainWindow is { IsLoaded: true } w ? w : null;
            var prompt = new HostKeyPromptWindow($"{host}:{port}", keyType, fingerprint,
                status == HostKeyStatus.Mismatch ? stored : null) { Owner = owner };
            prompt.ShowDialog();
            switch (prompt.Decision)
            {
                case HostKeyDecision.Trust:
                    _hostKeys.Trust(host, port, keyType, fingerprint);
                    return true;
                case HostKeyDecision.ConnectOnce:
                    return true;
                default:
                    return false;
            }
        });
    }

    /// <summary>Private key first when present, then password and keyboard-interactive with the same password.</summary>
    private AuthenticationMethod[] BuildAuthMethods(Credential cred)
    {
        DisposeAuthResources();
        var user = cred.Username!;
        var methods = new List<AuthenticationMethod>();

        if (!string.IsNullOrWhiteSpace(cred.PrivateKeyPem))
        {
            // TODO(SecPiet): key + passphrase live as managed strings / a MemoryStream copy while connecting.
            using var keyStream = new MemoryStream(Encoding.UTF8.GetBytes(cred.PrivateKeyPem));
            var keyFile = new PrivateKeyFile(keyStream, string.IsNullOrEmpty(cred.Passphrase) ? null : cred.Passphrase);
            _authResources.Add(keyFile);
            methods.Add(new PrivateKeyAuthenticationMethod(user, keyFile));
        }

        if (!string.IsNullOrEmpty(cred.Password))
        {
            var password = cred.Password;
            var pw = new PasswordAuthenticationMethod(user, password);
            _authResources.Add(pw);
            methods.Add(pw);

            var kbd = new KeyboardInteractiveAuthenticationMethod(user);
            kbd.AuthenticationPrompt += (_, e) =>
            {
                // Only answer hidden prompts ("Password:"); visible ones (e.g. OTP) are not supported yet.
                // TODO(DevPiet): forward other prompts to a dialog (MFA / OTP).
                foreach (var p in e.Prompts)
                    if (!p.IsEchoed) p.Response = password;
            };
            _authResources.Add(kbd);
            methods.Add(kbd);
        }

        if (methods.Count == 0) methods.Add(new NoneAuthenticationMethod(user));
        // TODO(DevPiet): SshOptions.AgentForwarding is not supported by SSH.NET; ignored.
        return [.. methods];
    }

    private void CloseConnection()
    {
        _readCts?.Cancel();
        _readCts?.Dispose();
        _readCts = null;

        var shell = _shell;
        var client = _client;
        _shell = null;
        _client = null;
        try
        {
            shell?.Dispose();
            if (client is not null)
            {
                if (client.IsConnected) client.Disconnect();
                client.Dispose();
            }
        }
        catch (Exception ex) when (ex is SshException or ObjectDisposedException or IOException or SocketException)
        {
            // Already gone.
        }
        DisposeAuthResources();
    }

    private void DisposeAuthResources()
    {
        foreach (var r in _authResources) r.Dispose();
        _authResources = [];
    }

    private void OnThemeChanged(object? sender, EventArgs e) => _terminal?.ApplyTheme();

    /// <summary>"JetBrains Mono, Consolas" (WPF) -> "\"JetBrains Mono\", Consolas, monospace" (CSS).</summary>
    internal static string CssFontFamily(string? preferred)
    {
        var wpf = preferred;
        if (string.IsNullOrWhiteSpace(wpf))
            wpf = Application.Current?.TryFindResource("MonoFont") is FontFamily f ? f.Source : "Consolas";
        var names = wpf.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.Replace("\"", string.Empty).Replace("'", string.Empty))
            .Where(n => n.Length > 0)
            .Select(n => n.Contains(' ') ? $"\"{n}\"" : n);
        return string.Join(", ", names.Append("monospace"));
    }

    private sealed class TerminalUnavailableException(Exception inner) : Exception(inner.Message, inner);
}
