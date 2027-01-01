using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.Views.Dialogs;
using Conduit.Core.Model;
using Conduit.Core.Sessions;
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

    /// <summary>The sign-in of <see cref="_client"/>. Can outlive a cancel: SSH.NET does not stop halfway.</summary>
    private Task? _signIn;
    private CancellationTokenSource? _readCts;
    private OutputCoalescer? _output;

    /// <summary>Minimum time between two terminal writes while output keeps coming (one frame at 120 Hz).</summary>
    private static readonly TimeSpan OutputInterval = TimeSpan.FromMilliseconds(8);

    /// <summary>Largest batch per web message (~350 KB of base64); the reader waits while this much is pending.</summary>
    private const int MaxPendingOutput = 256 * 1024;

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

    /// <summary>For the server to answer at all, and for every request without the user.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    /// <summary>SSH.NET counts the time a host key or sign-in question is open as waiting for the server.</summary>
    private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(3);

    protected override async Task ConnectCoreAsync(SessionConnectRequest request, CancellationToken ct)
    {
        await EnsureTerminalAsync();
        ct.ThrowIfCancellationRequested();
        var terminal = _terminal!;
        CloseConnection();

        var conn = request.Connection;
        var target = DisplayText.Clean(HostAddress.Display(conn.Address, conn.Port), 500); // no escape sequences from shared files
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
            info = new ConnectionInfo(conn.Address, conn.Port, cred.Username, BuildAuthMethods(cred, ct))
            {
                Timeout = SignInTimeout,
            };
        }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or ArgumentException or IOException)
        {
            FailInTerminal(Loc.Format("Ssh_KeyInvalid", ex.Message));
            return;
        }

        var client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        // Raised for every key exchange, also in the middle of a session (rekey): the accepted key is not asked again.
        // The server must answer within ConnectTimeout; after that the user gets the time to check a key or find a code.
        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connectCts.CancelAfter(ConnectTimeout);
        var answered = false;
        string? accepted = null;
        client.HostKeyReceived += (_, e) =>
        {
            if (!answered)
            {
                answered = true;
                try
                {
                    connectCts.CancelAfter(Timeout.InfiniteTimeSpan);
                }
                catch (ObjectDisposedException)
                {
                    e.CanTrust = false;   // too late, already given up
                    return;
                }
            }
            e.CanTrust = e.FingerPrintSHA256 == accepted || VerifyHostKey(conn.Address, conn.Port, e, ct);
            if (e.CanTrust) accepted = e.FingerPrintSHA256;
        };
        client.ErrorOccurred += (_, e) =>
        {
            _output?.FlushSoon();
            Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_client, client)) OnConnectionLost(e.Exception);
            });
        };
        _client = client;

        try
        {
            // SSH.NET raises HostKeyReceived on its own thread; keep the UI thread free for the prompt.
            var token = connectCts.Token;
            var signIn = _signIn = Task.Run(() => client.ConnectAsync(token), CancellationToken.None);
            await signIn.WaitAsync(token);   // gives up on time, also when SSH.NET itself keeps waiting
            ct.ThrowIfCancellationRequested();
            info.Timeout = ConnectTimeout;   // from here on no user is involved
            _shell = client.CreateShellStream("xterm-256color", (uint)terminal.Columns, (uint)terminal.Rows, 0, 0, 64 * 1024);
        }
        catch (Exception) when (!ReferenceEquals(_client, client))
        {
            // Closed or replaced meanwhile: the tab and its connection are no longer ours to change.
            throw new OperationCanceledException(ct);
        }
        catch (SshConnectionException ex) when (ex.DisconnectReason == DisconnectReason.HostKeyNotVerifiable)
        {
            CloseConnection();
            FailInTerminal(Loc.Get("Ssh_HostKeyRejected"));
            return;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            CloseConnection();
            FailInTerminal(Loc.Get("Ssh_Timeout"));
            return;
        }
        catch (Exception ex) when (ex is SshException or SocketException or IOException or TimeoutException or ProxyException)
        {
            CloseConnection();
            FailInTerminal(DescribeError(ex));
            return;
        }

        _readCts = new CancellationTokenSource();
        _output = new OutputCoalescer(a => Dispatcher.BeginInvoke(a), data => _terminal?.WriteBytes(data), OutputInterval, MaxPendingOutput);
        _ = ReadLoopAsync(_shell, _output, _readCts.Token);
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
        // A terminal that is hidden (other tab, lock screen) can still hold the Windows keyboard focus for a moment.
        // What is typed then, such as the master password, must not go to the server.
        // Answers of the terminal itself to a question from the server do go through: programs wait for them.
        if (!IsVisible && !TerminalReply.IsMatch(data)) return;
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

    /// <summary>Cursor position, device attributes, mode and colour reports: what xterm.js sends without a key press.</summary>
    internal static readonly Regex TerminalReply = new(
        @"\A(?:\x1b\[[?>=]?[0-9;]*(?:\$y|[cnR])|\x1b[P\]][^\x07\x1b]*(?:\x07|\x1b\\))+\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads the shell on a pool thread. Output goes through <see cref="OutputCoalescer"/>: one UI dispatch and one web
    /// message per batch (at most every <see cref="OutputInterval"/> under load) instead of one per read, and the read
    /// waits while <see cref="MaxPendingOutput"/> bytes are still waiting for the UI.
    /// </summary>
    private async Task ReadLoopAsync(ShellStream shell, OutputCoalescer output, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await shell.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n <= 0) break;
                await output.AppendAsync(buffer.AsSpan(0, n), ct).ConfigureAwait(false);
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
        if (ct.IsCancellationRequested) return;
        output.FlushSoon();   // the last output must reach the terminal before the "ended" line
        _ = Dispatcher.BeginInvoke(() => OnConnectionLost(null));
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
    private bool VerifyHostKey(string host, int port, HostKeyEventArgs e, CancellationToken ct)
    {
        var keyType = e.HostKeyName;
        var fingerprint = e.FingerPrintSHA256;
        return Dispatcher.Invoke(() =>
        {
            // Cancelled (the file was locked, the tab closed): SSH.NET does not stop halfway, so this has to.
            if (IsDisposed || ct.IsCancellationRequested) return false;
            if (_hostKeys.Check(host, port, keyType, fingerprint, out var stored) is not { } status) return false;
            if (status == HostKeyStatus.Trusted) return true;

            var owner = Application.Current?.MainWindow is { IsLoaded: true } w ? w : null;
            var prompt = new HostKeyPromptWindow(HostAddress.Display(host, port), keyType, fingerprint, stored, status == HostKeyStatus.Vouched) { Owner = owner };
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

    /// <summary>Private key first when present, then password, then keyboard-interactive.</summary>
    private AuthenticationMethod[] BuildAuthMethods(Credential cred, CancellationToken ct)
    {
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

        var password = string.IsNullOrEmpty(cred.Password) ? null : cred.Password;
        if (password is not null)
        {
            var pw = new PasswordAuthenticationMethod(user, password);
            _authResources.Add(pw);
            methods.Add(pw);
        }

        // Keyboard-interactive: password prompts get the stored password; anything else (MFA / OTP codes, a second
        // factor after the key, a password prompt when none is stored) is asked in a dialog.
        var kbd = new KeyboardInteractiveAuthenticationMethod(user);
        kbd.AuthenticationPrompt += (_, e) =>
        {
            foreach (var p in e.Prompts)
                p.Response = !p.IsEchoed && password is not null && IsPasswordPrompt(p.Request)
                    ? password
                    : AskServerPrompt(e.Instruction, p.Request, ct) ?? string.Empty;   // empty = cancelled, sign-in fails
        };
        // Not in _authResources: SSH.NET answers on a pool thread, and disposing the method while a question is still
        // open (timeout, lock) makes that thread throw, which ends the whole app. It holds only a wait handle.
        methods.Add(kbd);

        // Agent forwarding (SshOptions.AgentForwarding) is not supported by SSH.NET 2026.0.1; the option is ignored.
        return [.. methods];
    }

    /// <summary>"Password:", "user@host's password:", "Wachtwoord:" ... but not "Verification code:" or "Passcode:".</summary>
    internal static bool IsPasswordPrompt(string request) =>
        PasswordWords.Any(w => request.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] PasswordWords =
        ["password", "wachtwoord", "passwort", "mot de passe", "contraseña", "senha", "parola", "hasło"];

    /// <summary>Called on an SSH.NET thread: asks the user for one keyboard-interactive answer. Null = cancelled.</summary>
    private string? AskServerPrompt(string? instruction, string request, CancellationToken ct)
    {
        return Dispatcher.Invoke(() =>
        {
            if (IsDisposed || ct.IsCancellationRequested) return null;   // SSH.NET signs in on after a cancel
            var question = DisplayText.Clean(request, 500).Trim();
            var explanation = DisplayText.Clean(instruction, 1500, keepLines: true).Trim();
            var message = Loc.Format("Ssh_ServerAsks", explanation.Length == 0 ? question : $"{explanation}\n\n{question}")
                + $"\n\n{Loc.Get("Ssh_ServerAsksHint")}";
            var owner = Application.Current?.MainWindow is { IsLoaded: true } w ? w : null;
            var dialog = new PasswordPromptWindow(Loc.Format("Prompt_ConnectionTitle", Title), message) { Owner = owner };
            if (dialog.ShowDialog() != true || dialog.Password is not { } chars) return null;
            try
            {
                // SSH.NET takes the answer as a string.
                return new string(chars);
            }
            finally
            {
                SecretText.Clear(chars);
            }
        });
    }

    private void CloseConnection()
    {
        _readCts?.Cancel();
        _readCts?.Dispose();
        _readCts = null;
        _output?.Dispose();
        _output = null;

        var shell = _shell;
        var client = _client;
        var signIn = _signIn;
        var auth = _authResources;
        _shell = null;
        _client = null;
        _signIn = null;
        _authResources = [];

        // Disposing a client halfway its sign-in would leave a signed-in connection open that nobody owns any more.
        if (signIn is { IsCompleted: false })
            _ = signIn.ContinueWith(t =>
            {
                _ = t.Exception;   // nobody is waiting for it any more
                Release(shell, client, auth);
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        else
            Release(shell, client, auth);
    }

    private static void Release(ShellStream? shell, SshClient? client, List<IDisposable> auth)
    {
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
        foreach (var r in auth) r.Dispose();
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
