using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Conduit.App.Localization;
using Conduit.Core.Model;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// Preview host: shows "Connecting to X…" and then a neutral session surface.
/// It does not open a network connection. Replaced per protocol by JuniorPiet (see PlaceholderSessionFactory).
/// </summary>
public partial class PlaceholderSessionView : UserControl, ISessionView
{
    private readonly SessionConnectRequest _request;
    private CancellationTokenSource? _cts;

    public PlaceholderSessionView(SessionConnectRequest request)
    {
        _request = request;
        InitializeComponent();
        Title = request.Connection.Host.Name;
        Protocol = request.Connection.Host.Protocol;
        ProtocolIcon.Data = (Geometry)FindResource(Protocol == Protocol.Ssh ? "Icon.Terminal" : "Icon.Monitor");
        Loc.LanguageChanged += OnLanguageChanged;
        Render();
    }

    public string Title { get; }

    public Protocol Protocol { get; }

    public SessionState State { get; private set; } = SessionState.Idle;

    public string? LastError { get; private set; }

    public FrameworkElement View => this;

    public event EventHandler? StateChanged;

    public async Task ConnectAsync(SessionConnectRequest request, CancellationToken ct = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        SetState(SessionState.Connecting);
        try
        {
            await Task.Delay(900, _cts.Token);
            SetState(SessionState.Connected);
        }
        catch (OperationCanceledException)
        {
            SetState(SessionState.Disconnected);
        }
    }

    public void Disconnect()
    {
        _cts?.Cancel();
        SetState(SessionState.Disconnected);
    }

    public void Dispose()
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private void SetState(SessionState state)
    {
        if (State == state) return;
        State = state;
        Render();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Render();

    private void Render()
    {
        var c = _request.Connection;
        var target = $"{c.Address}:{c.Port}";
        var isTerminal = Protocol == Protocol.Ssh && State == SessionState.Connected;

        Terminal.Visibility = isTerminal ? Visibility.Visible : Visibility.Collapsed;
        Canvas.Visibility = isTerminal ? Visibility.Collapsed : Visibility.Visible;
        Busy.Visibility = State == SessionState.Connecting ? Visibility.Visible : Visibility.Collapsed;

        Headline.Text = State switch
        {
            SessionState.Connecting => Loc.Format("Session_ConnectingTo", Title),
            SessionState.Connected => Loc.Format("Session_ConnectedTo", Title),
            SessionState.Failed => Loc.Format("Session_FailedTo", Title),
            SessionState.Disconnected => Loc.Get("Session_Disconnected"),
            _ => Title,
        };
        Detail.Text = target;

        var user = _request.Credential?.Username;
        TerminalLine1.Text = (user is null ? Title : $"{user}@{Title}") + ":~$ ";
        TerminalLine2.Text = Loc.Get("Session_PreviewNote");
    }
}
