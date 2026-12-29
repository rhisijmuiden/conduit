using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Conduit.App.Localization;
using Conduit.App.Remote;
using Conduit.App.Services;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Resolution;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;

namespace Conduit.App.ViewModels;

/// <summary>
/// The file is linked to a connection server: refreshing its folders and hosts, and keeping them read-only.
/// Auto-lock can close the file at every await and while every dialog is open, so each step checks again that the
/// refresh still belongs to the open file.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Background refreshes keep at least this distance.</summary>
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan BlockedCheck = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaxBlockedWait = TimeSpan.FromMinutes(1);

    private enum RefreshReason
    {
        /// <summary>The file was just unlocked.</summary>
        Opened,

        /// <summary>Timer, or the app got the focus: must not get in the way of someone typing in a session.</summary>
        Background,

        /// <summary>The user clicked Refresh or Sign in.</summary>
        Clicked,
    }

    private readonly ServerServices _server;
    private CancellationTokenSource? _refreshing;

    /// <summary>List the user did not want to apply: only offered again after a click, also after an auto-lock.</summary>
    private (Guid DocumentId, string? ETag)? _declined;

    /// <summary>Status of the linked server; null for a file without a server.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLinked), nameof(CanEditTree), nameof(ReadOnlyText))]
    private ServerStatusViewModel? _serverStatus;

    public bool IsLinked => ServerStatus is not null;

    /// <summary>Folders and hosts of a server can only be looked at.</summary>
    public bool CanEditTree => IsUnlocked && !IsLinked;

    private bool CanEditSelection() => HasSelection() && !IsLinked;

    public string? ReadOnlyText => ServerStatus is { } s ? Loc.Format("Server_ReadOnly", s.ServerName) : null;

    /// <summary>The refresh that runs now, or the last one (tests wait for it).</summary>
    internal Task RefreshTask { get; private set; } = Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshServerAsync() => StartRefresh(RefreshReason.Clicked, SignInMode.Silent);

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task SignInServerAsync()
    {
        if (CurrentDocument?.Server is not { } link) return Task.CompletedTask;
        if (ServerSync.ParseAddress(link.Url) is { } address && !_server.Approved.Contains(address)
            && !_dialogs.Confirm(Loc.Get("Server_NewAddressTitle"),
                Loc.Format("Server_NewAddress", DisplayText.Clean(address.AbsoluteUri, 500)), Loc.Get("Server_SignIn")))
            return Task.CompletedTask;
        // Locked or another file while the question was open: then nobody agreed to this address.
        if (!ReferenceEquals(CurrentDocument?.Server, link)) return Task.CompletedTask;
        return StartRefresh(RefreshReason.Clicked,
            ServerStatus?.State == ServerState.NoAccess ? SignInMode.ChooseAccount : SignInMode.Interactive);
    }

    private bool CanRefresh() => ServerStatus is { IsRefreshing: false };

    /// <summary>Called by a timer and when the app gets the focus. Never shows a sign-in window.</summary>
    public Task RefreshServerIfDueAsync() =>
        CanRefresh() && !(ServerStatus!.LastAttempt is { } last && _server.Clock.GetUtcNow() - last < RefreshInterval)
            ? StartRefresh(RefreshReason.Background, SignInMode.Silent)
            : Task.CompletedTask;

    /// <summary>Shortcut keys reach the edit actions too. True = told the user why this is not possible.</summary>
    private bool ExplainReadOnly()
    {
        if (ReadOnlyText is not { } text) return false;
        _dialogs.Alert(Loc.Get("Server_ReadOnlyTitle"), text);
        return true;
    }

    /// <summary>After unlocking: the tree of the last refresh is already on the screen.</summary>
    private void RefreshAfterUnlock()
    {
        if (ServerStatus is null || CurrentDocument?.Server is not { } link) return;
        if (link.LastRefreshUtc is { } last && (_server.Clock.GetUtcNow() - last).Duration() < TimeSpan.FromMinutes(1))
            ServerStatus.LastAttempt = last;   // just linked, or locked and unlocked right away
        else
            _ = StartRefresh(RefreshReason.Opened, SignInMode.Silent);
    }

    private void CloseServerStatus()
    {
        _refreshing?.Cancel();
        ServerStatus = null;
    }

    private Task StartRefresh(RefreshReason reason, SignInMode mode)
    {
        if (_document is not { } document || document.Document.Server is not { } link || ServerStatus is not { IsRefreshing: false } status)
            return Task.CompletedTask;
        return RefreshTask = RefreshAsync(document, link, status, reason, mode);
    }

    /// <summary>The file this refresh started for is still open, and is not being locked.</summary>
    private bool IsCurrent(DocumentSession document) => ReferenceEquals(document, _document) && !_autoLocking;

    private async Task RefreshAsync(DocumentSession document, ServerLink link, ServerStatusViewModel status, RefreshReason reason, SignInMode mode)
    {
        using var cts = new CancellationTokenSource();
        _refreshing = cts;
        status.LastAttempt = _server.Clock.GetUtcNow();
        status.Set(ServerState.Refreshing);
        NotifyRefreshCommands();
        try
        {
            var result = await _server.Reader.ReadAsync(link, document.Document.MasterDocumentId, mode, cts.Token);
            if (result.Tree is { } tree)
                await ApplyTreeAsync(document, link, status, tree, result.Account, reason, cts.Token);
            else if (result.HasAccess)
                await KeepTreeAsync(document, link, status, result.Account);
            else
                await RemoveTreeAsync(document, link, status, result.Account, cts.Token);
        }
        catch (OperationCanceledException)
        {
            status.Set(ServerState.ChangesWaiting);   // the file is closed, so nobody sees it
        }
        catch (ServerException ex)
        {
            status.SetError(ex);
            // Offline and "sign in" speak for themselves in the status bar; these need an explanation.
            var explain = ex.Error is ServerError.NotSameServer or ServerError.Untrusted or ServerError.InvalidResponse
                or ServerError.UnsupportedVersion or ServerError.SignInFailed;
            if (explain && reason != RefreshReason.Background && await WhenFreeAsync(document, reason, CancellationToken.None))
                _dialogs.Alert(status.ServerName, ServerText.Describe(ex));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Nobody waits for a refresh, so a bug would go unseen and leave it "refreshing" for good.
            status.SetError(new ServerException(ServerError.InvalidResponse));
        }
        finally
        {
            if (ReferenceEquals(_refreshing, cts)) _refreshing = null;
            NotifyRefreshCommands();
        }
    }

    private void NotifyRefreshCommands()
    {
        RefreshServerCommand.NotifyCanExecuteChanged();
        SignInServerCommand.NotifyCanExecuteChanged();
    }

    // Preview and Apply run on the UI thread: the document may not change under them. Measured with 5,000 hosts: about
    // 200 ms together, and only when the server has changes (otherwise it answers 304).
    private async Task ApplyTreeAsync(DocumentSession document, ServerLink link, ServerStatusViewModel status, ServerTree tree,
        string account, RefreshReason reason, CancellationToken ct)
    {
        if (!await WhenFreeAsync(document, reason, ct))
        {
            status.Set(ServerState.ChangesWaiting);
            return;
        }

        var doc = document.Document;
        var preview = Try(() => ServerSync.Preview(doc, tree.Connections));
        if (preview.ReviewCount > 0)
        {
            // Stored accounts would go somewhere new: the user decides, but not in the middle of typing in a session.
            var ask = reason == RefreshReason.Clicked || (reason == RefreshReason.Opened && _declined != (doc.DocumentId, tree.ETag));
            if (!ask)
            {
                status.Set(ServerState.ChangesWaiting);
                return;
            }
            var apply = _dialogs.ConfirmUpdate(UpdateOverviewViewModel.ForServer(preview, status.ServerName));
            if (!IsCurrent(document))   // auto-lock closed the dialog: that is not a "no"
            {
                status.Set(ServerState.ChangesWaiting);
                return;
            }
            if (!apply)
            {
                _declined = (doc.DocumentId, tree.ETag);
                status.Set(ServerState.ChangesWaiting);
                return;
            }
        }

        _declined = null;
        await StoreAsync(document, link, status, tree.Connections, tree.ETag, account);
        status.Set(ServerState.UpToDate);
    }

    /// <summary>
    /// The server decides where an account goes. Changes are reviewed in the update overview, but only for accounts
    /// that are filled in; so once it is, the user sees the whole list before the first use.
    /// </summary>
    private async Task<bool> CheckAccountsAsync(DocumentSession document, IReadOnlyList<Credential> accounts)
    {
        var doc = document.Document;
        var hadEdits = IsDirty;
        foreach (var account in accounts)
        {
            if (!_dialogs.ConfirmAccount(new AccountCheckViewModel(account, AccountDestinations.Of(doc, account.Id)))) return false;
            if (!IsCurrent(document)) return false;
            doc.Server!.CheckedAccounts.Add(account.Id);
            MarkDirty();
        }
        if (!hadEdits) await SaveRefreshAsync(document);
        return IsCurrent(document);
    }

    /// <summary>Asks about the accounts this host uses, when that is still needed. False when the user cancelled.</summary>
    private async Task<bool> CheckAccountsAsync(DocumentSession document, Guid hostId)
    {
        if (document.Document.FindHost(hostId) is null) return true;
        var accounts = AccountDestinations.Unchecked(document.Document, ConnectionResolver.Resolve(document.Document, hostId));
        return accounts.Count == 0 || await CheckAccountsAsync(document, accounts);
    }

    /// <summary>Nothing changed on the server.</summary>
    private async Task KeepTreeAsync(DocumentSession document, ServerLink link, ServerStatusViewModel status, string account)
    {
        if (!ReferenceEquals(document, _document)) return;
        var now = _server.Clock.GetUtcNow();
        var newDay = link.LastRefreshUtc?.Date != now.Date;
        link.Account = account;
        link.LastRefreshUtc = now;
        status.Set(ServerState.UpToDate);
        // Writing the file every five minutes for a time stamp is too much; once a day keeps it honest.
        if (newDay && !IsDirty && !IsSaving && !_autoLocking && !_dialogs.AnyOpen) await SaveRefreshAsync(document);
    }

    /// <summary>Access was taken away: say so, then remove the server's folders and hosts. Own accounts stay in the vault.</summary>
    private async Task RemoveTreeAsync(DocumentSession document, ServerLink link, ServerStatusViewModel status, string account, CancellationToken ct)
    {
        var doc = document.Document;
        if (doc.Root.Folders.Count + doc.Root.Hosts.Count > 0 && doc.MasterDocumentId is { } id)
        {
            if (!await WhenFreeAsync(document, RefreshReason.Background, ct))
            {
                status.Set(ServerState.ChangesWaiting);
                return;
            }
            _dialogs.Alert(Loc.Get("Server_NoAccessTitle"), Loc.Format("Server_NoAccess", DisplayText.Clean(account), status.ServerName));
            if (!IsCurrent(document))
            {
                status.Set(ServerState.ChangesWaiting);
                return;
            }
            // Without the ETag: when access comes back the server must send the whole list again.
            var nothing = new RemoteConnections { DocumentId = id, Root = new Folder { Id = doc.Root.Id } };
            await StoreAsync(document, link, status, nothing, etag: null, account);
        }
        status.Set(ServerState.NoAccess);
    }

    /// <summary>Puts the server's tree in the open file. The caller has just checked that this is allowed now.</summary>
    private async Task StoreAsync(DocumentSession document, ServerLink link, ServerStatusViewModel status, RemoteConnections tree, string? etag, string account)
    {
        var hadEdits = IsDirty;
        Try(() => ServerSync.Apply(document.Document, tree));
        link.ETag = etag;
        link.Account = account;
        link.LastRefreshUtc = _server.Clock.GetUtcNow();
        ReplaceTree();
        Vault?.Reload();
        // Edits that are not saved yet stay the user's decision: the refresh then goes along with their save.
        if (hadEdits) MarkDirty();
        else await SaveRefreshAsync(document);
    }

    private async Task SaveRefreshAsync(DocumentSession document)
    {
        if (!await SaveCoreAsync(quiet: true) && ReferenceEquals(document, _document)) MarkDirty();
    }

    /// <summary>
    /// Waits until the document may change: no dialog open (it can show or edit the same objects), not saving, not
    /// locking, and nobody halfway through filling in an account. False = the file was closed, or it takes too long.
    /// </summary>
    private async Task<bool> WhenFreeAsync(DocumentSession document, RefreshReason reason, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; ReferenceEquals(document, _document); waited += BlockedCheck)
        {
            var filling = reason != RefreshReason.Clicked && CurrentPage == ShellPage.Vault && IsDirty;
            if (!_autoLocking && !IsSaving && !filling && !_dialogs.AnyOpen) return true;
            if (waited >= MaxBlockedWait) return false;
            await Task.Delay(BlockedCheck, ct);
        }
        return false;
    }

    private static T Try<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (InvalidOperationException)   // another connection list than this file was made from
        {
            throw new ServerException(ServerError.NotSameServer);
        }
        catch (Exception ex) when (ServerRefreshErrors.IsUnusableTree(ex))
        {
            throw new ServerException(ServerError.InvalidResponse);
        }
    }

    /// <summary>New tree with the same folders open and the same row selected.</summary>
    private void ReplaceTree()
    {
        var expanded = AllNodes().Where(n => n.IsExpanded).Select(n => n.Id).ToHashSet();
        var known = AllNodes().Select(n => n.Id).ToHashSet();
        if (SelectedNode is { } selected) _document!.Document.Settings.SelectedNodeId = selected.Id;
        RebuildTree();
        foreach (var node in AllNodes())
            if (known.Contains(node.Id)) node.IsExpanded = expanded.Contains(node.Id);
    }
}

internal static class ServerRefreshErrors
{
    /// <summary>What <see cref="ServerSync"/> throws for a list with duplicate ids, unknown values or missing parts.</summary>
    public static bool IsUnusableTree(Exception ex) =>
        ex is CorruptFileException or InvalidOperationException or KeyNotFoundException or NullReferenceException or ArgumentException;
}
