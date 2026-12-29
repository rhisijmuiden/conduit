using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Resolution;

namespace Conduit.App.ViewModels;

/// <summary>One open session tab. Owns the <see cref="ISessionView"/> and the status bar texts for it.</summary>
public sealed partial class SessionTabViewModel : ObservableObject, IDisposable
{
    private readonly Func<Guid, string?> _folderName;
    private readonly Dispatcher _dispatcher;

    public SessionTabViewModel(ISessionView session, SessionConnectRequest request, Func<Guid, string?> folderName)
    {
        Session = session;
        Request = request;
        _folderName = folderName;
        _dispatcher = Dispatcher.CurrentDispatcher;
        session.StateChanged += OnStateChanged;
        Loc.LanguageChanged += OnLanguageChanged;
    }

    public ISessionView Session { get; }

    public SessionConnectRequest Request { get; }

    public ResolvedConnection Connection => Request.Connection;

    public Guid HostId => Connection.Host.Id;

    public string Title => Session.Title;

    public Protocol Protocol => Session.Protocol;

    public object View => Session.View;

    public SessionState State => Session.State;

    public bool IsConnected => State == SessionState.Connected;

    [ObservableProperty]
    private bool _isActive;

    /// <summary>The group this session is shown in, null for a session on its own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInGroup))]
    private Guid? _groupId;

    [ObservableProperty]
    private string? _groupName;

    /// <summary>This tab carries the name of the group in the tab strip.</summary>
    [ObservableProperty]
    private bool _isFirstInGroup;

    public bool IsInGroup => GroupId is not null;

    public void SetGroup(GroupViewModel? group)
    {
        GroupId = group?.Id;
        GroupName = group?.Name;
    }

    public string StateText => State switch
    {
        SessionState.Connecting => Loc.Get("Status_Connecting"),
        SessionState.Connected => Loc.Get("Status_Connected"),
        SessionState.Failed => Session.LastError ?? Loc.Get("Status_Failed"),
        SessionState.Disconnected => Loc.Get("Status_Disconnected"),
        _ => Loc.Get("Status_Idle"),
    };

    /// <summary>"via rdgw.acme.nl:443" or "direct · 10.0.10.11:22".</summary>
    public string RouteText
    {
        get
        {
            var gw = Connection.Gateway;
            return gw.Enabled && gw.Host is not null
                ? Loc.Format("Status_RouteGateway", gw.Host, gw.Port, Connection.Address, Connection.Port)
                : Loc.Format("Status_RouteDirect", Connection.Address, Connection.Port);
        }
    }

    public string AccountText
    {
        get
        {
            var c = Request.Credential;
            if (c?.Username is null) return Loc.Get("Status_NoAccount");
            return string.IsNullOrEmpty(c.Domain) || Connection.Host.Protocol == Protocol.Ssh ? c.Username : $"{c.Domain}\\{c.Username}";
        }
    }

    public string CredentialSourceText => DescribeSource(Connection.Credentials, _folderName);

    /// <summary>Localized description of where a resolved credential came from.</summary>
    public static string DescribeSource(ResolvedCredential resolved, Func<Guid, string?> folderName)
    {
        if (resolved.SourceFolderId is { } folderId)
            return Loc.Format("Status_CredentialFromFolder", folderName(folderId) ?? "?");
        if (resolved.Credential is null && resolved.MustPrompt)
            return Loc.Get("Status_CredentialAsked");
        return Loc.Get("Status_CredentialOnHost");
    }

    public void Dispose()
    {
        Session.StateChanged -= OnStateChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        Session.Dispose();
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(() => OnStateChanged(sender, e));
            return;
        }
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(StateText));
        StateChangedOnUi?.Invoke(this, EventArgs.Empty);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => OnPropertyChanged(string.Empty);

    /// <summary>State change marshalled to the UI thread (for the shell to update tree dots).</summary>
    public event EventHandler? StateChangedOnUi;
}
