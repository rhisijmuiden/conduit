using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Conduit.App.Localization;
using Conduit.App.Remote;
using Conduit.App.Services;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Resolution;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;
using Conduit.Core.Updates;

namespace Conduit.App.ViewModels;

public enum ShellPage { Sessions, Vault, Settings }

/// <summary>Shell view model: file lifecycle, connection tree, session tabs, title bar and status bar.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppSettingsService _settings;
    private readonly DialogService _dialogs;
    private readonly ISessionFactory _sessionFactory;
    private readonly IUpdateService _updates;
    private DocumentSession? _document;

    public MainViewModel(AppSettingsService settings, DialogService dialogs, ISessionFactory sessionFactory, IUpdateService updates,
        ServerServices server)
    {
        _settings = settings;
        _dialogs = dialogs;
        _sessionFactory = sessionFactory;
        _updates = updates;
        _server = server;

        Unlock = new UnlockViewModel(OnUnlockedAsync, server, dialogs);
        Settings = new SettingsViewModel(settings, updates, OnPreferencesChanged);
        RefreshRecent();

        var last = settings.Current.LastFile;
        if (settings.Current.ReopenLastFile && last is not null && File.Exists(last))
            Unlock.ShowOpen(last);

        Sessions.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSessions));
            ArrangeTabs();
            UpdateConnectedFlags();
        };
        Loc.LanguageChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(SaveStateText));
            OnPropertyChanged(nameof(DocumentSummaryText));
            OnPropertyChanged(nameof(ReadOnlyText));
            ServerStatus?.RefreshText();
            foreach (var group in Groups) group.RefreshText();
        };
    }

    // ---------------- state ----------------

    public UnlockViewModel Unlock { get; }

    /// <summary>The open document, or null when locked. Used by session hosts (SSH known hosts).</summary>
    public ConnectionDocument? CurrentDocument => _document?.Document;

    public SettingsViewModel Settings { get; }

    [ObservableProperty]
    private VaultViewModel? _vault;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocked), nameof(CanEditTree))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SaveAndCloseVaultCommand), nameof(SaveAsCommand), nameof(ChangeMasterPasswordCommand), nameof(LockCommand),
        nameof(ExportCommand), nameof(ImportFromMasterCommand), nameof(NewFolderCommand), nameof(NewHostCommand),
        nameof(NewGroupCommand), nameof(EditGroupCommand), nameof(DeleteGroupCommand))]
    private bool _isUnlocked;

    public bool IsLocked => !IsUnlocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    private string _fileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveStateText), nameof(WindowTitle))]
    private bool _isDirty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveStateText))]
    private bool _isSaving;

    public string SaveStateText =>
        IsSaving ? Loc.Get("File_Saving") : IsDirty ? Loc.Get("File_Unsaved") : Loc.Get("File_Saved");

    public string WindowTitle => IsUnlocked ? $"{(IsDirty ? "• " : string.Empty)}{FileName} – Conduit" : "Conduit";

    public ObservableCollection<TreeNodeViewModel> RootNodes { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameCommand), nameof(DeleteCommand), nameof(PropertiesCommand), nameof(ConnectSelectedCommand))]
    private TreeNodeViewModel? _selectedNode;

    public ObservableCollection<SessionTabViewModel> Sessions { get; } = [];

    public bool HasSessions => Sessions.Count > 0;

    [ObservableProperty]
    private SessionTabViewModel? _activeSession;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSessionsPage), nameof(IsVaultPage), nameof(IsSettingsPage))]
    private ShellPage _currentPage = ShellPage.Sessions;

    // The side navigation binds CurrentPage two-way (keyboard / UI Automation select it without a click).
    partial void OnCurrentPageChanged(ShellPage value)
    {
        if (value == ShellPage.Vault && !IsUnlocked) CurrentPage = ShellPage.Sessions;
    }

    public bool IsSessionsPage => CurrentPage == ShellPage.Sessions;

    public bool IsVaultPage => CurrentPage == ShellPage.Vault;

    public bool IsSettingsPage => CurrentPage == ShellPage.Settings;

    public ObservableCollection<string> RecentFiles { get; } = [];

    public bool HasRecentFiles => RecentFiles.Count > 0;

    public bool IsTestChannel => _settings.Current.Channel == UpdateChannel.Test;

    public bool IsDarkTheme => ThemeService.Current == ThemeService.Dark;

    /// <summary>
    /// Two-way bound by the title bar EN/NL toggle, so mouse, keyboard (Tab to it, then Space) and UI Automation
    /// (SelectionItemPattern.Select) all switch the language: a RadioButton Command only runs on click.
    /// </summary>
    public string Language
    {
        get => Loc.Instance.Language;
        set => SetLanguage(value);
    }

    public string Version => _updates.CurrentVersion;

    public string DocumentSummaryText
    {
        get
        {
            if (_document is null) return string.Empty;
            var doc = _document.Document;
            return Loc.Format("Status_DocumentSummary",
                Loc.Plural("Count_Folder", doc.EnumerateFolders().Count()), Loc.Plural("Count_Host", doc.EnumerateHosts().Count()));
        }
    }

    // ---------------- quick connect (Ctrl+K) ----------------

    [ObservableProperty]
    private string _quickQuery = string.Empty;

    public ObservableCollection<TreeNodeViewModel> QuickResults { get; } = [];

    [ObservableProperty]
    private TreeNodeViewModel? _selectedQuickResult;

    [ObservableProperty]
    private bool _isQuickOpen;

    partial void OnQuickQueryChanged(string value)
    {
        QuickResults.Clear();
        var q = value.Trim();
        if (q.Length == 0)
        {
            IsQuickOpen = false;
            return;
        }

        foreach (var node in AllNodes().Where(n => n.IsHost &&
                     (n.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || n.Address.Contains(q, StringComparison.OrdinalIgnoreCase)))
                     .Take(8))
            QuickResults.Add(node);

        SelectedQuickResult = QuickResults.FirstOrDefault();
        IsQuickOpen = true;
    }

    [RelayCommand]
    private async Task QuickConnectAsync()
    {
        var target = SelectedQuickResult ?? QuickResults.FirstOrDefault();
        if (target is null) return;
        QuickQuery = string.Empty;
        IsQuickOpen = false;
        await ConnectAsync(target);
    }

    public void MoveQuickSelection(int delta)
    {
        if (QuickResults.Count == 0) return;
        var i = SelectedQuickResult is null ? -1 : QuickResults.IndexOf(SelectedQuickResult);
        i = (i + delta + QuickResults.Count) % QuickResults.Count;
        SelectedQuickResult = QuickResults[i];
    }

    // ---------------- file ----------------

    [RelayCommand]
    private async Task NewFileAsync()
    {
        var path = _dialogs.PickSaveFile(Loc.Get("File_DefaultName"), "Dialog_NewTitle");
        if (path is null) return;
        if (!await CloseDocumentAsync()) return;
        Unlock.ShowCreate(path);
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        var path = _dialogs.PickOpenFile();
        if (path is null) return;
        if (!await CloseDocumentAsync()) return;
        Unlock.ShowOpen(path);
    }

    [RelayCommand]
    private async Task OpenRecentAsync(string? path)
    {
        if (path is null) return;
        if (!File.Exists(path))
        {
            _dialogs.Alert(Loc.Get("File_NotFoundTitle"), Loc.Format("File_NotFound", path));
            _settings.Current.RecentFiles.Remove(path);
            _settings.Save();
            RefreshRecent();
            return;
        }
        if (_document is not null && string.Equals(_document.FilePath, path, StringComparison.OrdinalIgnoreCase)) return;
        if (!await CloseDocumentAsync()) return;
        Unlock.ShowOpen(path);
    }

    [RelayCommand]
    private void ShowWelcome() => Unlock.ShowWelcome();

    [RelayCommand]
    private async Task ConnectToServerAsync()
    {
        if (!await CloseDocumentAsync()) return;
        Unlock.ShowConnect();
    }

    [RelayCommand(CanExecute = nameof(IsUnlocked))]
    private async Task SaveAsync() => await SaveCoreAsync();

    /// <summary>Save button of the vault page: saves pending changes and returns to the sessions. Stays open when saving failed.</summary>
    [RelayCommand(CanExecute = nameof(IsUnlocked))]
    private async Task SaveAndCloseVaultAsync()
    {
        if (IsDirty && !await SaveCoreAsync()) return;
        if (CurrentPage == ShellPage.Vault) CurrentPage = ShellPage.Sessions;
    }

    [RelayCommand(CanExecute = nameof(IsUnlocked))]
    private async Task SaveAsAsync()
    {
        if (_document is null) return;
        var path = _dialogs.PickSaveFile(_document.FileName, "Dialog_SaveAsTitle");
        if (path is null || _document is not { } document) return;   // auto-lock can close the file while a dialog is open
        await RunSavingAsync(async () =>
        {
            CaptureDocumentSettings();
            await document.SaveAsAsync(path, null);
            FileName = document.FileName;
            _settings.AddRecent(path);
            RefreshRecent();
        });
    }

    [RelayCommand(CanExecute = nameof(IsUnlocked))]
    private async Task ChangeMasterPasswordAsync()
    {
        if (_document is not { } document) return;
        if (_dialogs.AskChangePassword() is not { } pw) return;
        try
        {
            if (await RunSavingAsync(() => document.ChangePasswordAsync(pw.Current, pw.New)))
                _dialogs.Alert(Loc.Get("ChangePassword_Title"), Loc.Get("ChangePassword_Done"));
        }
        catch (WrongPasswordException)
        {
            _dialogs.Alert(Loc.Get("ChangePassword_Title"), Loc.Get("ChangePassword_WrongCurrent"));
        }
        finally
        {
            SecretText.Clear(pw.Current);
        }
    }

    [RelayCommand(CanExecute = nameof(IsUnlocked))]
    private async Task LockAsync()
    {
        await WhenSavedAsync();
        if (_document is not { } document) return;
        var openSessions = Sessions.Count;
        if (openSessions > 0 &&
            !_dialogs.Confirm(Loc.Get("Lock_Title"), Loc.Format("Lock_ClosesSessions", Loc.Plural("Count_OpenSession", openSessions)), Loc.Get("Lock_Confirm")))
            return;

        // Locking keeps your work: pending changes are saved first.
        await WhenSavedAsync();   // a server refresh can have started a save while the question was open
        while (IsDirty && ReferenceEquals(document, _document))   // again when something changed during the save
        {
            if (!await SaveCoreAsync()) return;
            await WhenSavedAsync();
        }
        if (!ReferenceEquals(document, _document)) return;   // auto-locked meanwhile
        var path = document.FilePath;
        CloseDocumentCore();
        Unlock.ShowOpen(path);
    }

    private bool _autoLocking;

    /// <summary>Path and id of the auto-locked file whose sessions are still connected.</summary>
    private (string Path, Guid DocumentId)? _lockedWithSessions;

    /// <summary>
    /// Locks without asking: saves pending changes, cancels open dialogs, wipes the file and its password from memory.
    /// Unlike <see cref="LockAsync"/> the connected sessions keep running behind the lock screen, so a job on a server
    /// survives a coffee break. False = not possible now (still saving, or the file cannot be saved).
    /// </summary>
    public async Task<bool> AutoLockAsync()
    {
        if (_document is not { } document) return true;
        if (_autoLocking || IsSaving) return false;
        _autoLocking = true;
        try
        {
            // The user can come back at every await below: a new dialog or edit means another round. A native dialog
            // that refuses to close does not stop the lock.
            for (var round = 0; ; round++)
            {
                StopConnecting();   // could ask for a password or a host key on top of the lock screen
                await _dialogs.CancelAllAsync();
                if (!ReferenceEquals(document, _document)) return _document is null;
                if (IsSaving) return false;
                if (IsDirty)
                {
                    if (round >= 5 || !await SaveCoreAsync(quiet: true)) return false;
                    continue;
                }
                if (!_dialogs.AnyOpen || round >= 5) break;
            }

            // No await from here on, so nothing can come in between.
            StopConnecting();
            foreach (var session in Sessions.Select(t => t.Session).OfType<ILeavesFullScreen>().ToList())
                session.LeaveFullScreen();
            var connected = Sessions.Count(t => t.IsConnected);
            _lockedWithSessions = Sessions.Count > 0 ? (document.FilePath, document.Document.DocumentId) : null;
            var path = document.FilePath;
            _openGroupBeforeLock = OpenGroup?.Id;
            ForgetDocument();
            Unlock.ShowOpen(path, connected == 0
                ? Loc.Get("AutoLock_Notice")
                : Loc.Format("AutoLock_NoticeSessions", Loc.Plural("Count_OpenSession", connected)));
            return true;
        }
        finally
        {
            _autoLocking = false;
        }
    }

    private void StopConnecting()
    {
        foreach (var tab in Sessions.Where(t => t.State == SessionState.Connecting).ToList())
            tab.Session.Disconnect();
    }

    /// <summary>The user is back and the file could not be locked.</summary>
    public void ReportAutoLockFailed()
    {
        if (_document is not null) _dialogs.Alert(Loc.Get("AutoLock_FailedTitle"), Loc.Format("AutoLock_Failed", FileName));
    }

    [RelayCommand(CanExecute = nameof(IsUnlocked))]
    private void Export()
    {
        if (_document is null) return;
        _dialogs.ShowExport(new ExportViewModel(_document.Document, _document.FileName, _dialogs));
    }

    [RelayCommand(CanExecute = nameof(CanEditTree))]
    private async Task ImportFromMasterAsync()
    {
        if (ExplainReadOnly()) return;
        if (_document is not { } document) return;
        var path = _dialogs.PickOpenFile("Dialog_ImportTitle");
        if (path is null) return;
        if (_dialogs.AskPassword(Loc.Get("Import_PasswordTitle"), Loc.Format("Import_PasswordMessage", Path.GetFileName(path))) is not { } pw)
            return;

        ConnectionDocument master;
        try
        {
            master = await ConnectionFile.LoadAsync(path, pw);
        }
        catch (WrongPasswordException)
        {
            _dialogs.Alert(Loc.Get("Import_Title"), Loc.Get("Unlock_ErrorWrongPassword"));
            return;
        }
        catch (Exception ex) when (ex is CorruptFileException or IOException or UnauthorizedAccessException)
        {
            _dialogs.Alert(Loc.Get("Import_Title"), Loc.Get("Unlock_ErrorCorrupt"));
            return;
        }
        finally
        {
            SecretText.Clear(pw);
        }

        // A master file decides where your stored credentials are sent, so show what it changes first.
        MergeResult result;
        try
        {
            if (!ReferenceEquals(document, _document)) return;   // auto-locked while the file was loading
            var preview = MasterExport.PreviewUpdate(document.Document, master);
            if (!_dialogs.ConfirmUpdate(new UpdateOverviewViewModel(preview, Path.GetFileName(path)))) return;
            if (!ReferenceEquals(document, _document)) return;
            result = MasterExport.UpdateFromMaster(document.Document, master);
        }
        catch (CorruptFileException)
        {
            _dialogs.Alert(Loc.Get("Import_Title"), Loc.Get("Unlock_ErrorCorrupt"));
            return;
        }
        catch (InvalidOperationException)
        {
            _dialogs.Alert(Loc.Get("Import_Title"), Loc.Get("Import_ErrorOtherMaster"));
            return;
        }
        RebuildTree();
        Vault?.Reload();
        MarkDirty();
        _dialogs.Alert(Loc.Get("Import_Title"),
            Loc.Format("Import_Result", result.Added, result.Updated, result.Removed, Loc.Plural("Count_NewCredential", result.NewEmptySlots)));
    }

    /// <summary>Called by the window before it closes. False = stay open.</summary>
    public async Task<bool> CanCloseAsync()
    {
        if (!await CloseDocumentAsync()) return false;
        CloseAllSessions();   // sessions of an auto-locked file
        _settings.Save();
        return true;
    }

    // ---------------- tree ----------------

    [RelayCommand(CanExecute = nameof(CanEditTree))]
    private void NewFolder()
    {
        if (ExplainReadOnly()) return;
        if (_document is null) return;
        var (parentModel, parentNode) = InsertionPoint();
        var folder = new Folder { Name = Loc.Get("Tree_NewFolderName") };
        parentModel.Folders.Add(folder);
        var node = TreeNodeViewModel.ForFolder(folder, parentNode);
        InsertNode(parentNode, node, parentModel.Folders.Count - 1);
        MarkDirty();
        node.IsSelected = true;
        BeginRename(node);
    }

    [RelayCommand(CanExecute = nameof(CanEditTree))]
    private void NewHost()
    {
        if (ExplainReadOnly()) return;
        if (_document is null) return;
        var (parentModel, parentNode) = InsertionPoint();
        var host = new HostEntry { Name = Loc.Get("Tree_NewHostName"), Protocol = Protocol.Rdp };
        parentModel.Hosts.Add(host);

        var vm = new PropertiesViewModel(_document.Document, host, FolderName, isNew: true);
        if (!_dialogs.ShowProperties(vm))
        {
            parentModel.Hosts.Remove(host);
            return;
        }

        var node = TreeNodeViewModel.ForHost(host, parentNode);
        AddNodeLast(parentNode, node);
        MarkDirty();
        node.IsSelected = true;
    }

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private void Rename()
    {
        if (ExplainReadOnly()) return;
        if (SelectedNode is { } node) BeginRename(node);
    }

    public static void BeginRename(TreeNodeViewModel node)
    {
        node.EditName = node.Name;
        node.IsEditing = true;
    }

    public void CommitRename(TreeNodeViewModel node)
    {
        if (!node.IsEditing) return;
        node.IsEditing = false;
        var name = node.EditName.Trim();
        if (name.Length == 0 || name == node.Name) return;
        node.SetModelName(name);
        MarkDirty();
    }

    public static void CancelRename(TreeNodeViewModel node) => node.IsEditing = false;

    [RelayCommand(CanExecute = nameof(CanEditSelection))]
    private void Delete()
    {
        if (ExplainReadOnly()) return;
        if (_document is null || SelectedNode is not { } node) return;
        var message = node.IsFolder
            ? Loc.Format("Delete_FolderMessage", node.Name, Loc.Plural("Count_Host", node.SelfAndDescendants().Count(n => n.IsHost)))
            : Loc.Format("Delete_HostMessage", node.Name);
        if (!_dialogs.Confirm(Loc.Get("Delete_Title"), message, Loc.Get("Common_Delete"), danger: true) || _document is null) return;

        var parentModel = node.Parent?.Folder ?? _document.Document.Root;
        switch (node.Model)
        {
            case Folder f: parentModel.Folders.Remove(f); break;
            case HostEntry h: parentModel.Hosts.Remove(h); break;
        }
        _document.Document.RemoveFromGroups(node.SelfAndDescendants().Where(n => n.IsHost).Select(n => n.Id).ToHashSet());
        (node.Parent?.Children ?? RootNodes).Remove(node);
        SelectedNode = null;
        MarkDirty();
        RebuildGroups();
        OnPropertyChanged(nameof(DocumentSummaryText));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Properties()
    {
        if (_document is null || SelectedNode is not { } node) return;
        var vm = new PropertiesViewModel(_document.Document, node.Model, FolderName, isNew: false, readOnlyText: ReadOnlyText);
        if (!_dialogs.ShowProperties(vm)) return;
        node.Refresh();
        MarkDirty();
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task ConnectSelectedAsync()
    {
        if (SelectedNode is { IsHost: true } node) await ConnectAsync(node);
        else if (SelectedNode is { IsFolder: true } folder) folder.IsExpanded = !folder.IsExpanded;
    }

    private bool HasSelection() => SelectedNode is not null && IsUnlocked;

    // ---------------- sessions ----------------

    /// <param name="group">The group it is opened from. Without one it joins the open group when it is part of that.</param>
    public async Task ConnectAsync(TreeNodeViewModel node, GroupViewModel? group = null)
    {
        if (_document is null || node.Host is not { } host) return;
        var doc = _document.Document;

        ResolvedConnection resolved;
        try
        {
            resolved = ConnectionResolver.Resolve(doc, host.Id);
        }
        catch (KeyNotFoundException)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(resolved.Address))
        {
            _dialogs.Alert(Loc.Get("Connect_Title"), Loc.Format("Connect_NoAddress", host.Name));
            return;
        }
        host = resolved.Host;

        if (AccountDestinations.Unchecked(doc, resolved) is { Count: > 0 } accounts)
        {
            // Saving gives a server refresh room to change the host, so look everything up again.
            if (await CheckAccountsAsync(_document, accounts)) await ConnectAsync(node, group);
            return;
        }

        var credential = resolved.Credentials.Credential;
        // VNC: many servers want no sign-in or only a password, so the session asks once it knows.
        var isVnc = host.Protocol == Protocol.Vnc;
        var gatewayAddress = HostAddress.Display(resolved.Gateway.Host, resolved.Gateway.Port);
        var gatewayUsesSame = resolved.Gateway is { Enabled: true, Credentials: { } g }
            && (ReferenceEquals(g, resolved.Credentials) || SameSlot(g, resolved.Credentials));
        if (resolved.Credentials.MustPrompt && !isVnc)
        {
            credential = PromptCredential(Loc.Format("Prompt_ConnectionTitle", host.Name), resolved.Credentials,
                address: HostAddress.Display(resolved.Address, resolved.Port), askDomain: host.Protocol != Protocol.Ssh,
                gateway: gatewayUsesSame ? gatewayAddress : null);
            if (credential is null) return;
        }

        Credential? gatewayCredential = null;
        if (resolved.Gateway is { Enabled: true, Credentials: { } gw })
        {
            if (gatewayUsesSame) gatewayCredential = credential;
            else if (gw.MustPrompt)
            {
                gatewayCredential = PromptCredential(Loc.Format("Prompt_GatewayTitle", resolved.Gateway.Host ?? string.Empty), gw, gatewayAddress);
                if (gatewayCredential is null) return;
            }
            else gatewayCredential = gw.Credential;
        }

        // A session keeps its request for Reconnect. Not the empty account itself: filled in later, it would go out
        // from here without the question where it goes.
        var forSession = doc.Server is not null && credential is { HasSecret: false } empty
            ? new Credential { Id = empty.Id, Name = empty.Name, Kind = empty.Kind, Username = empty.Username, Domain = empty.Domain }
            : credential;
        var request = new SessionConnectRequest(resolved, forSession, gatewayCredential)
        {
            SaveCredential = isVnc && credential is { } slot && doc.FindVaultCredential(slot.Id) is not null
                ? answer =>
                {
                    // An open tab still thinks the account is empty: never write over one that was filled in since.
                    if (_document?.Document.FindVaultCredential(slot.Id) is { HasSecret: false }) SaveToVault(slot.Id, answer);
                }
                : null,
        };
        var view = _sessionFactory.Create(request);
        var tab = new SessionTabViewModel(view, request, FolderName);
        tab.StateChangedOnUi += (_, _) => UpdateConnectedFlags();
        tab.SetGroup(group ?? (OpenGroup is { } open && open.Contains(host.Id) ? open : null));
        Sessions.Add(tab);
        ActivateSession(tab);

        try
        {
            await view.ConnectAsync(request);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _dialogs.Alert(Loc.Get("Connect_Title"), Loc.Format("Connect_Failed", host.Name, ex.Message));
        }
    }

    /// <summary>The gateway names the same vault account as the connection: one question is enough.</summary>
    private static bool SameSlot(ResolvedCredential a, ResolvedCredential b) =>
        a.Credential is { } x && b.Credential is { } y && x.Id == y.Id;

    /// <summary>Asks for a credential. When it fills an empty vault slot, the user can keep it in the vault.</summary>
    private Credential? PromptCredential(string title, ResolvedCredential resolved, string address, bool askDomain = true, string? gateway = null)
    {
        var slot = resolved.Credential;
        var message = slot is not null && !string.IsNullOrEmpty(slot.Name)
            ? Loc.Format("Prompt_SlotMessage", slot.Name)
            : Loc.Get("Prompt_Message");
        // The name of a host says nothing about where the password goes; the address does.
        message += $"\n\n{Loc.Format("Prompt_Address", DisplayText.Clean(address, 500))}";
        if (gateway is not null) message += $"\n{Loc.Format("Prompt_AlsoGateway", DisplayText.Clean(gateway, 500))}";
        var answer = _dialogs.AskCredential(title, message, slot, canSaveToVault: slot is not null && slot.Id != Guid.Empty, askDomain);
        if (answer is null) return null;

        if (answer.SaveToVault && slot is not null) SaveToVault(slot.Id, answer.Credential);
        return answer.Credential;
    }

    /// <summary>Filling an empty slot (e.g. after importing a colleague's master file): keep it when the user asked to.</summary>
    private void SaveToVault(Guid slotId, Credential answer)
    {
        if (_document?.Document.FindVaultCredential(slotId) is not { } stored) return;
        stored.Username = answer.Username;
        stored.Domain = answer.Domain;
        stored.Password = answer.Password;
        MarkDirty();
        Vault?.Reload();
    }

    [RelayCommand]
    private void ActivateSession(SessionTabViewModel? tab)
    {
        if (tab is null) return;
        ActiveSession = tab;
        CurrentPage = ShellPage.Sessions;
    }

    partial void OnActiveSessionChanged(SessionTabViewModel? value)
    {
        foreach (var s in Sessions) s.IsActive = ReferenceEquals(s, value);
        if (value is not null) CurrentPage = ShellPage.Sessions;
        FollowActiveSession(value);
    }

    [RelayCommand]
    private void CloseSession(SessionTabViewModel? tab)
    {
        tab ??= ActiveSession;
        if (tab is null || IsLocked) return;   // Ctrl+W still arrives on the lock screen
        var wasActive = ReferenceEquals(ActiveSession, tab);   // the tab strip clears its selection when the tab goes
        var index = Tabs.IndexOf(tab);
        tab.Session.Disconnect();
        Sessions.Remove(tab);
        tab.Dispose();
        if (wasActive) ActiveSession = NeighbourOf(index, tab.GroupId);
    }

    [RelayCommand]
    private void NextSession() => CycleSession(+1);

    [RelayCommand]
    private void PreviousSession() => CycleSession(-1);

    private void CycleSession(int delta)
    {
        if (Tabs.Count == 0 || IsLocked) return;
        var i = ActiveSession is null ? 0 : Tabs.IndexOf(ActiveSession);
        ActivateSession(Tabs[(i + delta + Tabs.Count) % Tabs.Count]);
    }

    /// <summary>Runs on every session state change: one pass over the sessions, one over the tree.</summary>
    private void UpdateConnectedFlags()
    {
        var connected = new HashSet<Guid>();
        foreach (var s in Sessions)
            if (s.State is SessionState.Connected or SessionState.Connecting)
                connected.Add(s.HostId);
        foreach (var node in AllNodes())
            if (node.IsHost)
                node.IsConnected = connected.Contains(node.Id);
        UpdateGroupState();
    }

    // ---------------- shell ----------------

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = ThemeService.Current == ThemeService.Dark ? ThemeService.Light : ThemeService.Dark;
        ThemeService.Apply(next);
        _settings.Current.Theme = next;
        _settings.Save();
        OnPreferencesChanged();
    }

    [RelayCommand]
    private void SetLanguage(string? language)
    {
        if (language is null || language == Loc.Instance.Language) return;
        Loc.Instance.SetLanguage(language);
        _settings.Current.Language = Loc.Instance.Language;
        _settings.Save();
        OnPreferencesChanged();
    }

    [RelayCommand]
    private void ShowVault() => CurrentPage = IsUnlocked ? ShellPage.Vault : ShellPage.Sessions;

    [RelayCommand]
    private void ShowSettings() => CurrentPage = ShellPage.Settings;

    [RelayCommand]
    private void ShowSessions() => CurrentPage = ShellPage.Sessions;

    [RelayCommand]
    private void ShowInfo()
    {
        _dialogs.ShowInfo(new InfoViewModel(_updates, _settings));
        OnPreferencesChanged();
    }

    /// <summary>Theme, language or channel changed somewhere (settings page, title bar, info dialog).</summary>
    private void OnPreferencesChanged()
    {
        OnPropertyChanged(nameof(IsTestChannel));
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(Language));
        Settings.Refresh();
    }

    // ---------------- helpers ----------------

    private async Task OnUnlockedAsync(DocumentSession session)
    {
        // Sessions kept through an auto-lock only come back with the file they were opened from. Unlocking any other
        // file (a new one, a copy, the .bak with an old password) must not give access to them.
        if (_lockedWithSessions is { } locked &&
            !(string.Equals(locked.Path, session.FilePath, StringComparison.OrdinalIgnoreCase) && locked.DocumentId == session.Document.DocumentId))
            CloseAllSessions();
        _lockedWithSessions = null;

        AccountDestinations.ForgetEmpty(session.Document);
        _document = session;
        FileName = session.FileName;
        ServerStatus = session.Document.Server is { } link ? new ServerStatusViewModel(link, _server.Clock) : null;
        Vault = new VaultViewModel(session.Document, _dialogs, MarkDirty);
        RebuildTree();
        OpenGroup = FindGroup(_openGroupBeforeLock);
        _openGroupBeforeLock = null;
        IsDirty = false;
        IsUnlocked = true;
        CurrentPage = ShellPage.Sessions;
        _settings.AddRecent(session.FilePath);
        RefreshRecent();
        OnPropertyChanged(nameof(WindowTitle));
        RefreshAfterUnlock();
        await Task.CompletedTask;
    }

    /// <summary>Asks to save, closes all sessions and wipes the open document. False = user cancelled.</summary>
    private async Task<bool> CloseDocumentAsync()
    {
        await WhenSavedAsync();
        if (_document is null) return true;
        while (IsDirty)
        {
            var choice = _dialogs.Ask(Loc.Get("Unsaved_Title"), Loc.Format("Unsaved_Message", FileName),
                Loc.Get("Common_Save"), Loc.Get("Unsaved_Discard"));
            if (choice == DialogChoice.Cancel) return false;
            if (choice != DialogChoice.Primary) break;
            if (!await SaveCoreAsync()) return false;
        }
        CloseDocumentCore();
        return true;
    }

    private void CloseDocumentCore()
    {
        CloseAllSessions();
        ForgetDocument();
    }

    private void CloseAllSessions()
    {
        _lockedWithSessions = null;
        foreach (var tab in Sessions.ToList())
        {
            tab.Session.Disconnect();
            tab.Dispose();
        }
        Sessions.Clear();
        ActiveSession = null;
    }

    /// <summary>Wipes the password and drops everything that shows the file's content. Sessions are left alone.</summary>
    private void ForgetDocument()
    {
        QuickQuery = string.Empty;   // also closes the result list
        RootNodes.Clear();
        Groups.Clear();
        OpenGroup = null;
        SelectedGroup = null;
        SelectedNode = null;
        Vault = null;
        CloseServerStatus();
        _document?.Dispose();
        _document = null;
        IsDirty = false;
        IsUnlocked = false;
        CurrentPage = ShellPage.Sessions;
        OnPropertyChanged(nameof(WindowTitle));
    }

    private async Task<bool> SaveCoreAsync(bool quiet = false)
    {
        if (_document is not { } document) return false;
        return await RunSavingAsync(async () =>
        {
            if (!ReferenceEquals(document, _document)) return;   // closed while another save was running
            CaptureDocumentSettings();
            await document.SaveAsync();
        }, quiet);
    }

    /// <summary>One save at a time: two would write the same temporary file.</summary>
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private int _runningSaves;

    /// <summary>Counts edits, so an edit made while a save is running is not marked as saved.</summary>
    private int _changeVersion;

    /// <summary>
    /// A server refresh saves without being asked. Closing the file wipes the master password, so that has to wait for it.
    /// </summary>
    private async Task WhenSavedAsync()
    {
        await _saveGate.WaitAsync();
        _saveGate.Release();
    }

    /// <summary>Runs a save-like action. False when it failed (the user has been told, unless <paramref name="quiet"/>).</summary>
    private async Task<bool> RunSavingAsync(Func<Task> action, bool quiet = false)
    {
        var document = _document;
        _runningSaves++;
        // One at a time: two saves of the same file would write over each other. In line before IsSaving is announced,
        // so whoever locks or closes in answer to it waits behind this save.
        var turn = _saveGate.WaitAsync();
        IsSaving = true;
        Exception error;
        await turn;
        try
        {
            if (!ReferenceEquals(document, _document)) return false;   // closed or locked while waiting
            var version = _changeVersion;
            await action();
            if (_changeVersion == version) IsDirty = false;   // else something changed during the save
            return true;
        }
        catch (InvalidOperationException) when (quiet)   // the document changed while it was being written: try again later
        {
            return false;
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or WrongPasswordException))   // whatever it is, it must not stop auto-lock for good
        {
            error = ex;
        }
        finally
        {
            _saveGate.Release();
            IsSaving = --_runningSaves > 0;
        }
        // Not saving any more while this is open, so auto-lock can close it and try again.
        if (!quiet) _dialogs.Alert(Loc.Get("File_SaveFailedTitle"), Loc.Format("File_SaveFailed", error.Message));
        return false;
    }

    private void CaptureDocumentSettings()
    {
        if (_document is null) return;
        var s = _document.Document.Settings;
        s.OpenHostIds = Sessions.Select(t => t.HostId).Distinct().ToList();
        s.SelectedNodeId = SelectedNode?.Id;
    }

    public void MarkDirty()
    {
        _changeVersion++;
        IsDirty = true;
        OnPropertyChanged(nameof(DocumentSummaryText));
    }

    private void RebuildTree()
    {
        RootNodes.Clear();
        if (_document is null) return;
        var root = _document.Document.Root;
        foreach (var f in root.Folders) RootNodes.Add(TreeNodeViewModel.ForFolder(f, null));
        foreach (var h in root.Hosts) RootNodes.Add(TreeNodeViewModel.ForHost(h, null));

        // Expand top level folders by default, restore the selection when possible.
        foreach (var n in RootNodes.Where(n => n.IsFolder)) n.IsExpanded = true;
        var selected = _document.Document.Settings.SelectedNodeId;
        if (selected is not null && AllNodes().FirstOrDefault(n => n.Id == selected) is { } sel)
        {
            for (var p = sel.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
            sel.IsSelected = true;
        }
        RebuildGroups();
        UpdateConnectedFlags();
        OnPropertyChanged(nameof(DocumentSummaryText));
    }

    private (Folder Model, TreeNodeViewModel? Node) InsertionPoint()
    {
        var root = _document!.Document.Root;
        return SelectedNode switch
        {
            { IsFolder: true } f => (f.Folder!, f),
            { Parent: { } p } => (p.Folder!, p),
            _ => (root, null),
        };
    }

    /// <summary>Folders are listed before hosts inside a parent, like the model.</summary>
    private void InsertNode(TreeNodeViewModel? parent, TreeNodeViewModel node, int folderIndex)
    {
        var list = parent?.Children ?? RootNodes;
        list.Insert(Math.Min(folderIndex, list.Count), node);
        if (parent is not null) parent.IsExpanded = true;
        OnPropertyChanged(nameof(DocumentSummaryText));
    }

    private void AddNodeLast(TreeNodeViewModel? parent, TreeNodeViewModel node)
    {
        (parent?.Children ?? RootNodes).Add(node);
        if (parent is not null) parent.IsExpanded = true;
        OnPropertyChanged(nameof(DocumentSummaryText));
    }

    private IEnumerable<TreeNodeViewModel> AllNodes() => RootNodes.SelectMany(n => n.SelfAndDescendants());

    private string? FolderName(Guid id) => _document?.Document.FindFolder(id) is { } f
        ? (f.Name.Length == 0 ? Loc.Get("Tree_Root") : f.Name)
        : null;

    private void RefreshRecent()
    {
        RecentFiles.Clear();
        foreach (var f in _settings.Current.RecentFiles) RecentFiles.Add(f);
        OnPropertyChanged(nameof(HasRecentFiles));
        _ = RefreshWelcomeRecentAsync(_settings.Current.RecentFiles.ToList());
    }

    private int _recentCheck;

    /// <summary>
    /// The welcome page only lists recent files that still exist. File.Exists on a share that is offline can block
    /// for many seconds, so the check runs on the thread pool; the newest call wins.
    /// </summary>
    private async Task RefreshWelcomeRecentAsync(List<string> files)
    {
        var version = ++_recentCheck;
        var existing = await Task.Run(() => files.Where(File.Exists).ToList());
        if (version == _recentCheck) Unlock.SetRecent(existing);
    }
}
