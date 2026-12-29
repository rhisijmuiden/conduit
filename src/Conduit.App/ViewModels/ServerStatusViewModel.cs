using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.App.Remote;
using Conduit.App.Services;
using Conduit.Core.Model;

namespace Conduit.App.ViewModels;

public enum ServerState { UpToDate, Refreshing, Offline, SignInNeeded, NoAccess, WrongServer, ChangesWaiting }

/// <summary>The server part of the status bar. One per unlocked file that is linked to a server.</summary>
public sealed partial class ServerStatusViewModel : ObservableObject
{
    private readonly ServerLink _link;
    private readonly TimeProvider _clock;
    private ServerException? _error;

    public ServerStatusViewModel(ServerLink link, TimeProvider clock)
    {
        _link = link;
        _clock = clock;
        ServerName = ServerText.Name(link);
    }

    public string ServerName { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateText), nameof(DetailText), nameof(LastRefreshText), nameof(Summary), nameof(IsRefreshing),
        nameof(ShowSignIn), nameof(ShowRefresh))]
    private ServerState _state = ServerState.UpToDate;

    /// <summary>Start of the last refresh, also when it failed. Background refreshes keep their distance from it.</summary>
    internal DateTimeOffset? LastAttempt { get; set; }

    public bool IsRefreshing => State == ServerState.Refreshing;

    /// <summary>Signing in again helps: the session ended, or another account may have access.</summary>
    public bool ShowSignIn => State is ServerState.SignInNeeded or ServerState.NoAccess;

    public bool ShowRefresh => !ShowSignIn;

    public string StateText => Loc.Get(State switch
    {
        ServerState.UpToDate => "Server_StateUpToDate",
        ServerState.Refreshing => "Server_StateRefreshing",
        ServerState.Offline => "Server_StateOffline",
        ServerState.SignInNeeded => "Server_StateSignIn",
        ServerState.NoAccess => "Server_StateNoAccess",
        ServerState.WrongServer => "Server_StateWrongServer",
        _ => "Server_StateChangesWaiting",
    });

    /// <summary>What it means and what to do, for the tooltip and the screen reader.</summary>
    public string DetailText => State switch
    {
        ServerState.UpToDate => Loc.Format("Server_DetailUpToDate", ServerName),
        ServerState.Refreshing => Loc.Format("Server_DetailRefreshing", ServerName),
        ServerState.ChangesWaiting => Loc.Get("Server_DetailChangesWaiting"),
        ServerState.NoAccess => Loc.Get("Server_DetailNoAccess"),
        ServerState.Offline when _error is not null => $"{ServerText.Describe(_error)} {Loc.Get("Server_DetailOffline")}",
        _ when _error is not null => ServerText.Describe(_error),
        _ => Loc.Get("Server_DetailSignIn"),
    };

    public string LastRefreshText
    {
        get
        {
            if (_link.LastRefreshUtc is not { } last) return Loc.Get("Server_NeverRefreshed");
            var local = TimeZoneInfo.ConvertTime(last, _clock.LocalTimeZone);
            var today = _clock.GetLocalNow().Date;
            return Loc.Format("Server_LastRefresh", local.ToString(local.Date == today ? "t" : "g", Loc.Instance.Culture));
        }
    }

    public string Summary => $"{ServerName}: {StateText}. {LastRefreshText}. {DetailText}";

    public void Set(ServerState state)
    {
        _error = null;
        Show(state);
    }

    public void SetError(ServerException error)
    {
        _error = error;
        Show(error.Error switch
        {
            ServerError.SignInNeeded or ServerError.SignInFailed or ServerError.SignInCanceled => ServerState.SignInNeeded,
            ServerError.NotSameServer => ServerState.WrongServer,
            ServerError.NoAccess => ServerState.NoAccess,
            _ => ServerState.Offline,
        });
    }

    /// <summary>Also raised when the state stays the same: the time or the reason can be new.</summary>
    private void Show(ServerState state)
    {
        State = state;
        RefreshText();
    }

    public void RefreshText()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(DetailText));
        OnPropertyChanged(nameof(LastRefreshText));
        OnPropertyChanged(nameof(Summary));
    }
}

/// <summary>Texts about servers. Names come from the server, so they are cleaned before they are shown.</summary>
internal static class ServerText
{
    public static string Name(string? name, string url)
    {
        var clean = DisplayText.Clean(name, maxLength: 60).Trim();
        return clean.Length > 0 ? clean : Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost : DisplayText.Clean(url, 60);
    }

    public static string Name(ServerLink link) => Name(link.Name, link.Url);

    public static string Describe(ServerException ex) => ex.Error switch
    {
        ServerError.Unreachable => Loc.Get("Server_ErrorUnreachable"),
        ServerError.Untrusted => Loc.Get("Server_ErrorUntrusted"),
        ServerError.Unavailable => Loc.Get("Server_ErrorUnavailable"),
        ServerError.InvalidResponse => Loc.Get("Server_ErrorInvalidResponse"),
        ServerError.UnsupportedVersion => Loc.Get("Server_ErrorVersion"),
        ServerError.NotSameServer => Loc.Get("Server_ErrorNotSameServer"),
        ServerError.SignInUnavailable => Loc.Get("Server_ErrorSignInUnavailable"),
        ServerError.SignInFailed => Loc.Format("Server_ErrorSignInFailed", DisplayText.Clean(ex.Code, 60)),
        ServerError.SignInCanceled => Loc.Get("Server_ErrorSignInCanceled"),
        ServerError.NoAccess => Loc.Get("Server_DetailNoAccess"),
        _ => Loc.Get("Server_DetailSignIn"),
    };
}
