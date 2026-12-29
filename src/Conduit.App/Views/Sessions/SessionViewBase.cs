using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Conduit.App.Localization;
using Conduit.Core.Model;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// Shared plumbing for the protocol hosts: state + StateChanged on the UI thread, the status overlay
/// (connecting / ended / failed + reconnect) and the content slot for the actual session surface.
/// <para>HwndHost based content (ActiveX, WebView2) is always drawn on top of WPF ("airspace"), so the overlay
/// and the content are never visible at the same time: subclasses decide via <see cref="IsContentVisible"/>.</para>
/// </summary>
public abstract class SessionViewBase : UserControl, ISessionView
{
    private readonly Border _contentHost = new();
    private readonly SessionStatusOverlay _overlay = new();
    private CancellationTokenSource? _connectCts;
    private bool _disposed;

    protected SessionViewBase(SessionConnectRequest request, string iconKey)
    {
        Request = request;
        Title = request.Connection.Host.Name;
        Protocol = request.Connection.Host.Protocol;
        Focusable = false;

        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "BgBrush");
        root.Children.Add(_contentHost);
        root.Children.Add(_overlay);
        Content = root;

        _overlay.SetIcon(iconKey);
        _overlay.ReconnectRequested += (_, _) => _ = ConnectAsync(Request);
        Loc.LanguageChanged += OnLanguageChanged;
        Render();
    }

    public string Title { get; }

    public Protocol Protocol { get; }

    public SessionState State { get; private set; } = SessionState.Idle;

    public string? LastError { get; private set; }

    public FrameworkElement View => this;

    public event EventHandler? StateChanged;

    protected SessionConnectRequest Request { get; private set; }

    protected bool IsDisposed => _disposed;

    /// <summary>The session surface (WindowsFormsHost, WebView2, ...).</summary>
    protected FrameworkElement? SessionContent
    {
        get => _contentHost.Child as FrameworkElement;
        set => _contentHost.Child = value;
    }

    /// <summary>Called on the UI thread. Never throws: failures end in <see cref="SessionState.Failed"/>.</summary>
    public async Task ConnectAsync(SessionConnectRequest request, CancellationToken ct = default)
    {
        if (_disposed || State is SessionState.Connecting) return;
        Request = request;
        LastError = null;
        _connectCts?.Dispose();
        var cts = _connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = cts.Token;   // Dispose may null the source while we wait
        SetState(SessionState.Connecting);
        try
        {
            await WhenLoadedAsync(token);
            await ConnectCoreAsync(request, token);
        }
        catch (OperationCanceledException)
        {
            // Not when a quick reconnect already started the next attempt.
            if (!_disposed && ReferenceEquals(_connectCts, cts)) SetState(SessionState.Disconnected);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_disposed && ReferenceEquals(_connectCts, cts)) Fail(DescribeError(ex));
        }
    }

    public void Disconnect()
    {
        _connectCts?.Cancel();
        if (_disposed) return;
        DisconnectCore();
        if (State is SessionState.Connecting or SessionState.Connected) SetState(SessionState.Disconnected);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.LanguageChanged -= OnLanguageChanged;
        _connectCts?.Cancel();
        _connectCts?.Dispose();
        _connectCts = null;
        DisposeCore();
        GC.SuppressFinalize(this);
    }

    /// <summary>Starts the connection. May return before it is established; call <see cref="SetState"/> when it is.</summary>
    protected abstract Task ConnectCoreAsync(SessionConnectRequest request, CancellationToken ct);

    protected abstract void DisconnectCore();

    protected abstract void DisposeCore();

    /// <summary>True when the session surface should be shown instead of the overlay.</summary>
    protected abstract bool IsContentVisible(SessionState state);

    /// <summary>Localized text for an exception from the protocol library.</summary>
    protected virtual string DescribeError(Exception ex) => Loc.Format("Session_ErrorReason", ex.Message);

    /// <summary>Thread safe; raises <see cref="StateChanged"/> on the UI thread.</summary>
    protected void SetState(SessionState state)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetState(state));
            return;
        }
        if (_disposed || State == state) return;
        State = state;
        if (state is SessionState.Connecting or SessionState.Connected) LastError = null;
        Render();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Thread safe. <paramref name="error"/> must already be localized.</summary>
    protected void Fail(string error)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Fail(error));
            return;
        }
        if (_disposed) return;
        LastError = error;
        if (State == SessionState.Failed)
        {
            Render();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        else SetState(SessionState.Failed);
    }

    protected void Render()
    {
        var showContent = IsContentVisible(State);
        _contentHost.Visibility = showContent ? Visibility.Visible : Visibility.Hidden;
        _overlay.Visibility = showContent ? Visibility.Collapsed : Visibility.Visible;
        if (showContent) return;

        var c = Request.Connection;
        var headline = State switch
        {
            SessionState.Connecting => Loc.Format("Session_ConnectingTo", Title),
            SessionState.Connected => Loc.Format("Session_ConnectedTo", Title),
            SessionState.Failed => Loc.Format("Session_FailedTo", Title),
            SessionState.Disconnected => Loc.Get("Session_Disconnected"),
            _ => Title,
        };
        _overlay.Show(headline, HostAddress.Display(c.Address, c.Port), State == SessionState.Failed ? LastError : null,
            busy: State == SessionState.Connecting,
            canReconnect: State is SessionState.Disconnected or SessionState.Failed && CanReconnect);
    }

    /// <summary>False hides the reconnect button (e.g. protocol not available).</summary>
    protected virtual bool CanReconnect => true;

    /// <summary>
    /// The shell adds the view to the tree right before ConnectAsync; HwndHost children only get a window once
    /// the element is loaded and laid out. Waits at most 10 s (then connects anyway; the host reports its own error
    /// if it has no window); Disconnect / Dispose cancel the wait through <paramref name="ct"/>.
    /// </summary>
    private async Task WhenLoadedAsync(CancellationToken ct)
    {
        if (!IsLoaded)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnLoaded(object s, RoutedEventArgs e) => tcs.TrySetResult();
            Loaded += OnLoaded;
            try
            {
                await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            }
            catch (TimeoutException)
            {
                // Connect anyway; the host reports its own error if it has no window.
            }
            finally
            {
                Loaded -= OnLoaded;
            }
        }
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded, ct);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Render();
}
