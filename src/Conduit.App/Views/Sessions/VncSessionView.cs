using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.Views.Dialogs;
using Conduit.Core.Model;
using Conduit.Core.Vnc;
using Microsoft.Web.WebView2.Core;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// VNC host. <see cref="VncConnection"/> (Conduit.Core) owns the socket, TLS and most sign-in methods; noVNC in
/// <see cref="VncWebView"/> draws the screen and handles keyboard and mouse. Bytes go server -> <see cref="VncPump"/> ->
/// page, and page -> channel -> server. Everything that belongs to one connection lives in an <see cref="Attempt"/>, so
/// a late callback of an old connection can never touch a new one.
/// </summary>
public sealed class VncSessionView : SessionViewBase
{
    private readonly IHostKeyStore _hostKeys;
    private readonly VncSessionStrip _strip = new();
    private readonly Border _screenHost = new();
    private Attempt? _attempt;

    /// <summary>
    /// What the user typed for this tab, so a reconnect does not ask again. Dropped when the server refuses it. Apart,
    /// because a server that first asked for an account must not get that password by asking for a VNC password later.
    /// </summary>
    private Credential? _typedAccount;
    private Credential? _typedPassword;

    public VncSessionView(SessionConnectRequest request, IHostKeyStore hostKeys) : base(request, "Icon.Monitor")
    {
        _hostKeys = hostKeys;
        var options = request.Connection.Host.Vnc;
        _strip.ViewOnly = options.ViewOnly;
        _strip.FitToWindow = options.ScaleToFit;
        _strip.ViewOnlyChanged += (_, _) => ApplyViewOnly();
        _strip.FitToWindowChanged += (_, _) => _attempt?.Web?.SetScale(_strip.FitToWindow);
        _strip.CtrlAltDelRequested += (_, _) =>
        {
            _attempt?.Web?.SendCtrlAltDel();
            _attempt?.Web?.Focus();   // the next thing typed is meant for the sign-in screen
        };

        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.Children.Add(_strip);
        Grid.SetRow(_screenHost, 1);
        _screenHost.SetResourceReference(Border.BackgroundProperty, "TerminalBrush");
        layout.Children.Add(_screenHost);
        SessionContent = layout;

        ThemeService.ThemeChanged += OnThemeChanged;
        IsVisibleChanged += (_, _) =>
        {
            ApplyViewOnly();
            if (IsVisible && State == SessionState.Connected) _attempt?.Web?.Focus();
        };
    }

    /// <summary>
    /// A hidden screen (other tab, lock screen) can still hold the Windows keyboard focus for a moment. What is typed
    /// then, such as the master password, must not go to the server.
    /// </summary>
    private bool RefusesInput => _strip.ViewOnly || !IsVisible;

    private void ApplyViewOnly() => _attempt?.Web?.SetViewOnly(RefusesInput);

    protected override bool IsContentVisible(SessionState state) =>
        _attempt?.Web is not null && state is SessionState.Connecting or SessionState.Connected;

    protected override async Task ConnectCoreAsync(SessionConnectRequest request, CancellationToken ct)
    {
        CloseAttempt();
        var attempt = _attempt = new Attempt(this, request, ct);
        try
        {
            await attempt.RunAsync();
        }
        catch (Exception) when (!ReferenceEquals(_attempt, attempt))
        {
            return;   // disconnected, closed or replaced meanwhile; that code already set the state
        }
        catch (Exception ex)
        {
            CloseAttempt();
            ForgetRefusedCredential(ex);
            throw;   // the base class shows DescribeError
        }
        if (!ReferenceEquals(_attempt, attempt)) return;
        _strip.Connected = true;
        ApplyViewOnly();   // may have changed while connecting
        SetState(SessionState.Connected);
        if (IsVisible) attempt.Web?.Focus();
    }

    protected override void DisconnectCore() => CloseAttempt();

    protected override void DisposeCore()
    {
        ThemeService.ThemeChanged -= OnThemeChanged;
        CloseAttempt();
        _typedAccount = _typedPassword = null;
    }

    protected override string DescribeError(Exception ex) => ex switch
    {
        VncException v => WithReason(Loc.Get(v.Error switch
        {
            VncError.Refused => "Vnc_ErrorRefused",
            VncError.AuthFailed => "Vnc_ErrorAuth",
            VncError.NoSupportedSecurity => "Vnc_ErrorSecurity",
            VncError.ServerNotTrusted => "Vnc_ErrorNotTrusted",
            VncError.Tls => "Vnc_ErrorTls",
            _ => "Vnc_ErrorProtocol",
        }), v.ServerReason),
        ServerClosedException or EndOfStreamException => Loc.Get("Vnc_ErrorClosed"),
        TimeoutException => Loc.Get("Ssh_Timeout"),
        ScreenUnavailableException { InnerException: WebView2RuntimeNotFoundException } => Loc.Get("Vnc_WebViewMissing"),
        ScreenUnavailableException s => Loc.Format("Vnc_ScreenFailed", s.InnerException?.Message ?? s.Message),
        _ => Loc.Format("Session_ErrorReason", ex.Message),
    };

    private static string WithReason(string text, string? reason) =>
        string.IsNullOrEmpty(reason) ? text : Loc.Format("Vnc_WithReason", text, reason);

    /// <summary>A running session ended: by the server (null) or because of an error.</summary>
    private void OnEnded(Attempt attempt, Exception? error)
    {
        if (IsDisposed || !ReferenceEquals(_attempt, attempt)) return;
        CloseAttempt();
        if (error is null) SetState(SessionState.Disconnected);
        else Fail(DescribeError(error));
    }

    private void CloseAttempt()
    {
        var attempt = _attempt;
        _attempt = null;
        _strip.Connected = false;
        _screenHost.Child = null;
        attempt?.Close();
    }

    private void ShowScreen(VncWebView web, VncProtection protection, bool signInOnly)
    {
        _strip.SetProtection(protection, signInOnly);
        _screenHost.Child = web.Element;
        Render();
    }

    private void ForgetRefusedCredential(Exception ex)
    {
        if (ex is VncException { Error: VncError.AuthFailed }) _typedAccount = _typedPassword = null;   // reconnect asks again
    }

    private void OnThemeChanged(object? sender, EventArgs e) => _attempt?.Web?.ApplyTheme();

    /// <summary>Stored or typed credential, else asks. Null = cancelled. UI thread.</summary>
    private VncCredentials? GetCredentials(SessionConnectRequest request, bool needsUsername, CancellationToken ct)
    {
        var stored = request.Credential;
        var mayAnswer = MayAnswer(stored, needsUsername);
        var credential = (needsUsername ? _typedAccount : _typedPassword) ?? (mayAnswer ? Usable(stored, needsUsername) : null);
        if (credential is null)
        {
            var save = request.SaveCredential;
            var emptySlot = save is not null && string.IsNullOrEmpty(stored?.Password) && !string.IsNullOrEmpty(stored?.Name) &&
                            mayAnswer;   // never save a VNC password over an account
            var message = emptySlot ? Loc.Format("Prompt_SlotMessage", stored!.Name)
                : Loc.Get(needsUsername ? "Prompt_Message" : mayAnswer ? "Vnc_PasswordPrompt" : "Vnc_PasswordPromptAccount");
            // The name of a host says nothing about where the password goes; the address does.
            var address = DisplayText.Clean(HostAddress.Display(request.Connection.Address, request.Connection.Port), 500);
            message += $"\n\n{Loc.Format("Prompt_Address", address)}";
            var dialog = new CredentialPromptWindow(Loc.Format("Prompt_ConnectionTitle", Title), message, stored,
                canSaveToVault: emptySlot, passwordOnly: !needsUsername);
            if (ShowDialog(dialog, ct) != true || dialog.Result is not { } answer) return null;
            credential = answer.Credential;
            if (needsUsername) _typedAccount = credential;
            else _typedPassword = credential;
            if (answer.SaveToVault) save?.Invoke(credential);
        }
        return new VncCredentials(needsUsername ? AccountName(credential) : null, credential.Password ?? string.Empty);
    }

    /// <summary>
    /// The classic VNC password check has no username and gives a listener enough to guess the password offline. An
    /// account (with a username) is therefore never used for it, also because someone in between can ask for this check
    /// instead of the safer one the real server uses.
    /// </summary>
    internal static bool MayAnswer(Credential? stored, bool needsUsername) =>
        needsUsername || string.IsNullOrWhiteSpace(stored?.Username);

    /// <summary>
    /// Sign-ins done by the page that hand the account to whoever answers: MS-Logon II (113, 64-bit key exchange), Tight
    /// with a username (16, readable) and Apple (30: the server picks the key exchange numbers and proves nothing).
    /// </summary>
    internal static bool ExposesLogin(int pageSecurityType, bool needsUsername) =>
        pageSecurityType is 30 or 113 || (pageSecurityType == 16 && needsUsername);

    internal static Credential? Usable(Credential? credential, bool needsUsername) =>
        credential is not null && !string.IsNullOrEmpty(credential.Password) &&
        (!needsUsername || !string.IsNullOrWhiteSpace(credential.Username)) ? credential : null;

    internal static string AccountName(Credential credential) =>
        string.IsNullOrWhiteSpace(credential.Domain) ? credential.Username ?? string.Empty : $"{credential.Domain}\\{credential.Username}";

    /// <summary>Trusted before, or asks. False while the file is locked: nothing can be checked then. UI thread.</summary>
    private bool VerifyServer(string host, int port, VncServerIdentity identity, CancellationToken ct)
    {
        if (_hostKeys.Check(host, port, identity.KeyType, identity.Fingerprint, out var stored) is not { } status) return false;
        if (status == HostKeyStatus.Trusted) return true;

        var prompt = new HostKeyPromptWindow(HostAddress.Display(host, port), identity.KeyType, identity.Fingerprint, stored);
        ShowDialog(prompt, ct);
        if (prompt.Decision == HostKeyDecision.Trust) _hostKeys.Trust(host, port, identity.KeyType, identity.Fingerprint);
        return prompt.Decision != HostKeyDecision.Cancel;
    }

    /// <summary>
    /// Is any identity stored for this server? A stored key of any type is enough for that answer. Also true while the
    /// file is locked, so a server without an identity is never accepted without a question.
    /// </summary>
    internal static bool HasKnownIdentity(IHostKeyStore store, string host, int port) =>
        store.Check(host, port, VncServerIdentity.X509, string.Empty, out _) != HostKeyStatus.Unknown;

    private static bool ConfirmDanger(string titleKey, string message, string confirmKey, CancellationToken ct)
    {
        var dialog = new MessageDialog(Loc.Get(titleKey), message, Loc.Get(confirmKey), null, Loc.Get("Common_Cancel"), danger: true);
        ShowDialog(dialog, ct);
        return dialog.Choice == DialogChoice.Primary;
    }

    /// <summary>Modal on the main window; closes by itself when the connection attempt is cancelled.</summary>
    private static bool? ShowDialog(Window dialog, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        dialog.Owner = Application.Current?.MainWindow is { IsLoaded: true } w ? w : null;
        using var closeOnCancel = ct.Register(() => dialog.Dispatcher.BeginInvoke(dialog.Close));
        var result = dialog.ShowDialog();
        ct.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>
    /// One connection, from TCP connect to the end. Fields are used on the UI thread; the pump, the writer and the
    /// handshake callbacks come from pool threads and only touch what is thread safe, or go through the dispatcher.
    /// </summary>
    private sealed class Attempt : IVncHandshakeCallbacks
    {
        /// <summary>Longest silence while connecting. Does not count while a question is open.</summary>
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

        /// <summary>How long noVNC may take to report the end after the server closed the connection.</summary>
        private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);

        /// <summary>More unsent bytes than this and the server is not reading any more.</summary>
        private const long MaxUnsent = 16 * 1024 * 1024;

        private readonly VncSessionView _view;
        private readonly SessionConnectRequest _request;
        private readonly Dispatcher _dispatcher;
        private readonly CancellationTokenSource _life;
        private readonly CancellationToken _alive;
        private readonly PausableTimeout _timeout = new(ConnectTimeout);
        private readonly TaskCompletionSource _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<byte[]> _toServer = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        private readonly VncClipboard _clipboard = new();
        private VncConnection? _connection;
        private VncPump? _pump;
        private Task _io = Task.CompletedTask;
        private long _unsent;
        private bool _closed;
        private bool _askedByPage;
        private Exception? _ending;
        private bool _endingStarted;

        public Attempt(VncSessionView view, SessionConnectRequest request, CancellationToken ct)
        {
            _view = view;
            _request = request;
            _dispatcher = view.Dispatcher;
            _life = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _alive = _life.Token;
        }

        public VncWebView? Web { get; private set; }

        private string Host => _request.Connection.Address;

        private int Port => _request.Connection.Port;

        private bool SharesClipboard => _request.Connection.Host.Vnc.ShareClipboard && !_view._strip.ViewOnly;

        /// <summary>Completes when the remote screen is there; throws when it does not get that far.</summary>
        public async Task RunAsync()
        {
            using var connecting = CancellationTokenSource.CreateLinkedTokenSource(_alive, _timeout.Token);
            try
            {
                await ConnectAsync(connecting.Token);
            }
            catch (OperationCanceledException) when (_timeout.Token.IsCancellationRequested && !_alive.IsCancellationRequested)
            {
                throw new TimeoutException();
            }
            finally
            {
                _timeout.Stop();
            }
        }

        /// <summary>UI thread. No callback of this attempt does anything after this.</summary>
        public void Close()
        {
            if (_closed) return;
            _closed = true;
            _life.Cancel();
            _timeout.Stop();
            _connected.TrySetCanceled();
            _toServer.Writer.TryComplete();
            Web?.Dispose();
            Web = null;
            _ = CleanUpAsync();
        }

        private async Task CleanUpAsync()
        {
            try
            {
                if (_connection is not null) await _connection.DisposeAsync().ConfigureAwait(false);
                await _io.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // Already gone.
            }
            _life.Dispose();
        }

        private async Task ConnectAsync(CancellationToken ct)
        {
            // Before anything is asked: without WebView2 there is nothing to show.
            try
            {
                await AssetWebView.GetEnvironmentAsync();
            }
            catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException)
            {
                throw new ScreenUnavailableException(ex);
            }

            var socket = await ConnectSocketAsync(ct);
            _timeout.Restart();
            // Takes the stream over, also on failure. Its questions come from a pool thread, see AskAsync.
            var connection = await VncConnection.OpenAsync(new NetworkStream(socket, ownsSocket: true), Host, this, ct);
            if (_closed)
            {
                await connection.DisposeAsync();
                throw new OperationCanceledException();
            }
            _connection = connection;
            _timeout.Restart();

            var web = Web = CreateWeb();
            _view.ShowScreen(web, connection.Protection, signInOnly: connection.PageSecurityType == 6);
            try
            {
                using var ownTimeout = _timeout.Pause();   // the page load has its own limit
                await web.InitializeAsync(_view.RefusesInput, _view._strip.FitToWindow, Loc.Format("Vnc_ScreenName", _view.Title));
            }
            catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or TimeoutException or System.Runtime.InteropServices.COMException)
            {
                throw new ScreenUnavailableException(ex);
            }
            ct.ThrowIfCancellationRequested();

            _pump = new VncPump(DeliverAsync);
            _io = Task.WhenAll(Task.Run(() => ReadAsync(connection, _pump)), Task.Run(() => WriteAsync(connection)));
            await _connected.Task.WaitAsync(ct);
        }

        private async Task<Socket> ConnectSocketAsync(CancellationToken ct)
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 30);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 10);
                await socket.ConnectAsync(Host, Port, ct);
                return socket;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        private VncWebView CreateWeb()
        {
            var web = new VncWebView();
            web.Connected += () => _connected.TrySetResult();
            web.Disconnected += OnPageDisconnected;
            web.Sent += OnPageSent;
            web.Acknowledged += count => _pump?.Acknowledge(count);
            web.CredentialsNeeded += needsUsername => _ = AnswerCredentialsAsync(needsUsername);
            web.ServerKeyReceived += key => _ = AnswerServerKeyAsync(key);
            web.SecurityFailed += reason => _ending = new VncException(VncError.AuthFailed, "Sign-in failed.", reason);
            web.ClipboardReceived += text =>
            {
                // Only while the user works in this window: a server must not replace what they copied elsewhere.
                if (SharesClipboard && _view.IsVisible && _view.State == SessionState.Connected && Window.GetWindow(_view) is { IsActive: true })
                    _clipboard.PutLocal(text);
            };
            web.PasteRequested += () =>
                Web?.Paste(SharesClipboard && _view.IsVisible && _view.State == SessionState.Connected ? _clipboard.TakeLocal() : null);
            web.Crashed += () => End(new ScreenUnavailableException(new InvalidOperationException(Loc.Get("Vnc_ScreenCrashed"))));
            return web;
        }

        // ---------------- bytes ----------------

        /// <summary>Pump -> page. The text is made here, on the pump's thread; the UI thread only passes it on.</summary>
        private Task DeliverAsync(ReadOnlyMemory<byte> data)
        {
            var message = VncWebView.RxMessage(data.Span);
            return _dispatcher.InvokeAsync(() => Web?.Write(message), DispatcherPriority.Input, _alive).Task;
        }

        private async Task ReadAsync(VncConnection connection, VncPump pump)
        {
            Exception? error = null;
            try
            {
                await pump.RunAsync(connection.ReadAsync, _alive).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = ex;
            }
            OnConnectionGone(error);
        }

        private async Task WriteAsync(VncConnection connection)
        {
            try
            {
                await foreach (var data in _toServer.Reader.ReadAllAsync(_alive).ConfigureAwait(false))
                {
                    await connection.WriteAsync(data, _alive).ConfigureAwait(false);
                    CryptographicOperations.ZeroMemory(data);   // keystrokes, and for some servers the password
                    Interlocked.Add(ref _unsent, -data.Length);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                OnConnectionGone(ex);
            }
        }

        private void OnPageSent(byte[] data)
        {
            if (Interlocked.Add(ref _unsent, data.Length) > MaxUnsent) End(new TimeoutException());
            else _toServer.Writer.TryWrite(data);
        }

        // ---------------- end of the session ----------------

        /// <summary>
        /// Pool thread. The page may still have the server's last words to handle (why the sign-in failed), so it gets
        /// the close first and reports back through <see cref="OnPageDisconnected"/>.
        /// </summary>
        private void OnConnectionGone(Exception? error)
        {
            if (_alive.IsCancellationRequested) return;
            _dispatcher.InvokeAsync(async () =>
            {
                if (_closed || _endingStarted) return;
                _endingStarted = true;
                _ending ??= error;
                Web?.Close();
                await Task.Delay(CloseTimeout);
                End(_ending);
            }, DispatcherPriority.Input);   // same priority as DeliverAsync: after the last bytes
        }

        private void OnPageDisconnected(bool clean)
        {
            if (_endingStarted || clean) End(_ending);
            else End(_ending ?? new VncException(VncError.Protocol, "noVNC ended the session."));
        }

        /// <summary>UI thread. Null = the server ended it without an error.</summary>
        private void End(Exception? error)
        {
            if (_closed) return;
            if (_connected.Task.IsCompletedSuccessfully) _view.OnEnded(this, error);
            else _connected.TrySetException(error ?? new ServerClosedException());
        }

        // ---------------- questions during the handshake ----------------

        public Task<VncCredentials?> GetCredentialsAsync(VncCredentialRequest request, CancellationToken ct) =>
            AskAsync(token => _view.GetCredentials(_request, request.NeedsUsername, token), ct);

        public Task<bool> VerifyServerAsync(VncServerIdentity identity, CancellationToken ct) =>
            AskAsync(token => _view.VerifyServer(Host, Port, identity, token), ct);

        public Task RememberServerAsync(VncServerIdentity identity, CancellationToken ct) => AskAsync(_ =>
        {
            if (_view._hostKeys.Check(Host, Port, identity.KeyType, identity.Fingerprint, out var _) != HostKeyStatus.Trusted)
                _view._hostKeys.Trust(Host, Port, identity.KeyType, identity.Fingerprint);
            return true;
        }, ct);

        public Task<bool> ConfirmExposedLoginAsync(CancellationToken ct) =>
            AskAsync(token => ConfirmDanger("Vnc_ExposedTitle", Loc.Format("Vnc_ExposedMessage", HostAddress.Display(Host, Port)), "Vnc_ExposedConfirm", token), ct);

        public Task<bool> ConfirmNoIdentityAsync(CancellationToken ct) => AskAsync(token =>
            !HasKnownIdentity(_view._hostKeys, Host, Port) ||
            ConfirmDanger("Vnc_NoIdentityTitle", Loc.Format("Vnc_NoIdentityMessage", HostAddress.Display(Host, Port)), "Vnc_NoIdentityConfirm", token), ct);

        /// <summary>Runs a question on the UI thread while the connect timeout stands still.</summary>
        private async Task<T> AskAsync<T>(Func<CancellationToken, T> question, CancellationToken ct)
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, _alive);
            using var _ = _timeout.Pause();
            // Always a new dispatcher operation: a dialog must not open inside a WebView2 event.
            return await _dispatcher.InvokeAsync(() => question(either.Token), DispatcherPriority.Normal, either.Token);
        }

        /// <summary>
        /// The page does this sign-in itself. noVNC repeats the question while it waits, so only the first one counts;
        /// it never gets a second try on the same connection.
        /// </summary>
        private async Task AnswerCredentialsAsync(bool needsUsername)
        {
            if (_askedByPage || _connection?.PageSecurityType is null) return;   // signed in already: nothing to ask
            _askedByPage = true;
            try
            {
                var exposed = _connection is { PageSecurityType: { } type } && ExposesLogin(type, needsUsername);
                if (exposed && !await ConfirmExposedLoginAsync(_alive)) throw new OperationCanceledException();
                var answer = await GetCredentialsAsync(new VncCredentialRequest(needsUsername), _alive) ?? throw new OperationCanceledException();
                Web?.SendCredentials(needsUsername ? answer.Username ?? string.Empty : null, answer.Password ?? string.Empty);
            }
            catch (OperationCanceledException)
            {
                CancelByUser();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                End(ex);
            }
        }

        private async Task AnswerServerKeyAsync(byte[] key)
        {
            try
            {
                var identity = new VncServerIdentity(VncServerIdentity.Rsa, VncWebView.KeyFingerprint(key));
                if (await VerifyServerAsync(identity, _alive)) Web?.Approve();
                else End(new VncException(VncError.ServerNotTrusted, "Server key refused."));
            }
            catch (OperationCanceledException)
            {
                CancelByUser();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                End(ex);
            }
        }

        /// <summary>Same end as cancelling a question of the handshake: the tab goes back to "disconnected".</summary>
        private void CancelByUser() => _connected.TrySetCanceled(CancellationToken.None);
    }

    /// <summary>Cancels <see cref="Token"/> after a time in which <see cref="Pause"/> does not count. Thread safe.</summary>
    internal sealed class PausableTimeout
    {
        private readonly CancellationTokenSource _source;
        private readonly TimeSpan _time;
        private readonly Lock _gate = new();
        private int _pauses;
        private bool _stopped;

        public PausableTimeout(TimeSpan time)
        {
            _time = time;
            _source = new CancellationTokenSource(time);
            Token = _source.Token;
        }

        public CancellationToken Token { get; }

        /// <summary>Stands still until the result is disposed, then starts again with the full time.</summary>
        public IDisposable Pause()
        {
            lock (_gate)
            {
                _pauses++;
                if (!_stopped) _source.CancelAfter(Timeout.InfiniteTimeSpan);
            }
            return new Resume(this);
        }

        /// <summary>The next step starts with the full time.</summary>
        public void Restart() => Pause().Dispose();

        /// <summary>For good: the token will not be cancelled any more.</summary>
        public void Stop()
        {
            lock (_gate)
            {
                if (_stopped) return;
                _stopped = true;
                _source.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }

        private sealed class Resume(PausableTimeout owner) : IDisposable
        {
            private bool _done;

            public void Dispose()
            {
                lock (owner._gate)
                {
                    if (_done) return;
                    _done = true;
                    if (--owner._pauses == 0 && !owner._stopped) owner._source.CancelAfter(owner._time);
                }
            }
        }
    }

    /// <summary>The server hung up while we were still connecting, without saying why.</summary>
    private sealed class ServerClosedException : Exception;

    private sealed class ScreenUnavailableException(Exception inner) : Exception(inner.Message, inner);
}
