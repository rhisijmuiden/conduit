using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using Conduit.App.Localization;
using Conduit.App.Remote;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Storage;
using static Conduit.App.Tests.BehaviourTests;

namespace Conduit.App.Tests;

/// <summary>Linking a file to a server, refreshing it, and everything that can come in between.</summary>
public sealed class ServerFlowTests : IDisposable
{
    private const string Password = "correct horse";
    private readonly string _dir = Directory.CreateTempSubdirectory("conduit-tests").FullName;
    private readonly FakeServer _server = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeClock _clock = new();
    private readonly Sessions _sessions = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string FilePath => Path.Combine(_dir, "conduit.example.com.cdx");

    // ---------------- helpers ----------------

    private sealed class Session(SessionConnectRequest request) : ISessionView
    {
        private readonly Border _view = new();
        public SessionConnectRequest Request => request;
        public string Title => request.Connection.Host.Name;
        public Protocol Protocol => request.Connection.Host.Protocol;
        public SessionState State { get; private set; }
        public string? LastError => null;
        public FrameworkElement View => _view;
        public event EventHandler? StateChanged;

        public Task ConnectAsync(SessionConnectRequest r, CancellationToken ct = default)
        {
            State = SessionState.Connected;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public void Disconnect() => State = SessionState.Disconnected;

        public void Dispose() { }
    }

    private sealed class Sessions : ISessionFactory
    {
        public List<Session> Created { get; } = [];

        public ISessionView Create(SessionConnectRequest request)
        {
            Created.Add(new Session(request));
            return Created[^1];
        }
    }

    private static SecureString Secure(string text)
    {
        var s = new SecureString();
        foreach (var c in text) s.AppendChar(c);
        return s;
    }

    private MainViewModel NewVm()
    {
        WpfApp.Use(ThemeService.Dark, "en");
        return new MainViewModel(TestDocs.TempSettings(), _dialogs, _sessions, new FakeUpdates(), _server.For(_dir, _clock));
    }

    private static void EnterAddress(MainViewModel vm)
    {
        Wait(vm.ConnectToServerCommand.ExecuteAsync(null));
        vm.Unlock.Connect.Address = "conduit.example.com";
        Wait(vm.Unlock.Connect.CheckCommand.ExecuteAsync(null));
    }

    private static void ChoosePassword(MainViewModel vm, string password = Password)
    {
        using var pw = Secure(password);
        Wait(vm.Unlock.CreateAsync(pw, pw));
    }

    private static void Unlock(MainViewModel vm, string password = Password)
    {
        using var pw = Secure(password);
        Wait(vm.Unlock.UnlockAsync(pw));
    }

    /// <summary>A linked, unlocked file with the server's tree, saved.</summary>
    private MainViewModel Linked()
    {
        var vm = NewVm();
        EnterAddress(vm);
        Wait(vm.Unlock.Connect.SignInCommand.ExecuteAsync(null));
        ChoosePassword(vm);
        Assert.True(vm.IsUnlocked, vm.Unlock.ErrorText ?? vm.Unlock.Connect.ErrorText);
        return vm;
    }

    private void FillAccount(MainViewModel vm)
    {
        var item = Assert.Single(vm.Vault!.Items);
        item.Username = "own";
        item.Password = "own-pw";
        Wait(vm.SaveCommand.ExecuteAsync(null));
        Assert.False(vm.IsDirty);
    }

    private void ChangeServer(Action<ConnectionDocument> change)
    {
        change(_server.Master);
        _server.ETag = $"\"{Guid.NewGuid():N}\"";
    }

    private static HostEntry Srv01(ConnectionDocument doc) => doc.Root.Folders[0].Hosts[0];

    private static ConnectionDocument OnDisk(string path) => Wait(ConnectionFile.LoadAsync(path, Password.ToCharArray()));

    private void Tick(MainViewModel vm)
    {
        _clock.Now += MainViewModel.RefreshInterval;
        Wait(vm.RefreshServerIfDueAsync());
    }

    // ---------------- linking ----------------

    [Fact]
    public void First_link_makes_a_file_with_the_tree_and_empty_accounts() => WpfApp.Run(() =>
    {
        var vm = NewVm();
        EnterAddress(vm);
        var connect = vm.Unlock.Connect;
        Assert.True(connect.IsSignInStep);
        Assert.Equal("Acme Conduit", connect.ServerName);
        Assert.Equal(FilePath, connect.TargetPath);
        Assert.Empty(_server.SignIns);   // no window before the click

        Wait(connect.SignInCommand.ExecuteAsync(null));
        Assert.Single(_server.SignIns);
        Assert.True(vm.Unlock.IsCreateMode);
        Assert.False(File.Exists(FilePath));

        ChoosePassword(vm, "short");
        Assert.NotNull(vm.Unlock.ErrorText);
        Assert.False(File.Exists(FilePath));

        ChoosePassword(vm);
        Assert.True(vm.IsUnlocked, vm.Unlock.ErrorText);
        Assert.Equal(ServerState.UpToDate, vm.ServerStatus!.State);
        Assert.Equal("Refreshed 09:00", vm.ServerStatus.LastRefreshText.Replace("9:00 AM", "09:00").Replace("9:00\u202FAM", "09:00"));
        Assert.Equal(1, _server.Reads);   // not a second time right after linking

        var doc = OnDisk(FilePath);
        Assert.Equal("srv01", Srv01(doc).Name);
        Assert.False(Assert.Single(doc.Vault).HasSecret);
        Assert.Equal((FakeServer.Url, FakeServer.User, "\"1\""), (doc.Server!.Url, doc.Server.Account, doc.Server.ETag));
        Assert.Equal([FilePath], Directory.GetFiles(_dir));   // no drafts left behind
    });

    [Theory]
    [InlineData("http://conduit.example.com")]
    [InlineData("not an address")]
    [InlineData("")]
    public void Unusable_address_stays_on_the_first_step(string address) => WpfApp.Run(() =>
    {
        var vm = NewVm();
        vm.Unlock.ShowConnect();
        vm.Unlock.Connect.Address = address;
        Wait(vm.Unlock.Connect.CheckCommand.ExecuteAsync(null));
        Assert.Equal(Loc.Get("Link_ErrorAddress"), vm.Unlock.Connect.ErrorText);
        Assert.True(vm.Unlock.Connect.IsAddressStep);
    });

    [Fact]
    public void Linking_without_access_makes_no_file() => WpfApp.Run(() =>
    {
        _server.TreeError = ServerError.NoAccess;
        var vm = NewVm();
        EnterAddress(vm);
        Wait(vm.Unlock.Connect.SignInCommand.ExecuteAsync(null));
        Assert.Contains(FakeServer.User, vm.Unlock.Connect.ErrorText);
        Assert.True(vm.Unlock.IsConnectMode);
        Assert.Empty(Directory.GetFiles(_dir));
    });

    [Fact]
    public void Going_back_drops_a_sign_in_that_is_still_running() => WpfApp.Run(() =>
    {
        var vm = NewVm();
        EnterAddress(vm);
        _server.Hold = new TaskCompletionSource();
        var signingIn = vm.Unlock.Connect.SignInCommand.ExecuteAsync(null);
        vm.ShowWelcomeCommand.Execute(null);
        _server.Hold.SetResult();
        Wait(signingIn);
        Assert.True(vm.Unlock.IsWelcomeMode);
        Assert.Null(vm.Unlock.Connect.ErrorText);
    });

    [Fact]
    public void Existing_file_for_the_server_is_unlocked_not_replaced() => WpfApp.Run(() =>
    {
        FillAccount(Linked());

        var vm = NewVm();
        EnterAddress(vm);
        Assert.True(vm.Unlock.IsOpenMode);
        Assert.Equal(FilePath, vm.Unlock.FilePath);
        Unlock(vm, "wrong password");
        Assert.True(vm.IsLocked);
        Unlock(vm);
        Assert.True(vm.IsUnlocked);
        Assert.Equal("own-pw", Assert.Single(vm.CurrentDocument!.Vault).Password);
        Assert.Single(_server.SignIns);   // only the first link asked
    });

    [Fact]
    public void Existing_file_of_something_else_stays_and_gets_a_neighbour() => WpfApp.Run(() =>
    {
        Wait(ConnectionFile.SaveAsync(FilePath, TestDocs.Sample(), Password.ToCharArray()));
        var before = File.ReadAllBytes(FilePath);

        var vm = NewVm();
        EnterAddress(vm);
        Unlock(vm);
        Assert.True(vm.IsLocked);
        Assert.True(vm.Unlock.IsConnectMode);
        Assert.NotNull(vm.Unlock.Connect.NoticeText);

        Wait(vm.Unlock.Connect.SignInCommand.ExecuteAsync(null));
        ChoosePassword(vm);
        Assert.Equal(Path.Combine(_dir, "conduit.example.com (2).cdx"), vm.Unlock.FilePath);
        Assert.True(vm.IsUnlocked, vm.Unlock.ErrorText);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    });

    [Fact]
    public void File_that_appears_while_choosing_a_password_is_not_replaced() => WpfApp.Run(() =>
    {
        var vm = NewVm();
        EnterAddress(vm);
        Wait(vm.Unlock.Connect.SignInCommand.ExecuteAsync(null));
        File.WriteAllText(FilePath, "someone else's");
        ChoosePassword(vm);
        Assert.True(vm.IsLocked);
        Assert.NotNull(vm.Unlock.ErrorText);
        Assert.Equal("someone else's", File.ReadAllText(FilePath));
        Assert.Single(Directory.GetFiles(_dir));
    });

    // ---------------- refreshing ----------------

    [Fact]
    public void Silent_refresh_applies_and_saves_and_keeps_sessions_and_accounts() => WpfApp.Run(() =>
    {
        var vm = Linked();
        FillAccount(vm);
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        vm.RootNodes[0].IsExpanded = false;

        ChangeServer(m => m.Root.Folders.Add(new Folder { Name = "Lab" }));
        Tick(vm);

        Assert.Equal(["Acme", "Lab"], vm.RootNodes.Select(n => n.Name));
        Assert.False(vm.RootNodes[0].IsExpanded);
        Assert.True(vm.RootNodes[0].Children[0].IsConnected);
        Assert.Single(vm.Sessions);
        Assert.Equal(ServerState.UpToDate, vm.ServerStatus!.State);
        Assert.False(vm.IsDirty);
        Assert.Empty(_dialogs.Alerts);
        Assert.Empty(_dialogs.Updates);

        var doc = OnDisk(FilePath);
        Assert.Equal(2, doc.Root.Folders.Count);
        Assert.Equal("own-pw", Assert.Single(doc.Vault).Password);
        Assert.Equal(_server.ETag, doc.Server!.ETag);
    });

    [Fact]
    public void Opening_shows_the_last_tree_at_once_and_refreshes_behind_it() => WpfApp.Run(() =>
    {
        Linked();
        _clock.Now += TimeSpan.FromHours(1);
        ChangeServer(m => m.Root.Folders.Add(new Folder { Name = "Lab" }));

        var vm = NewVm();
        _server.Hold = new TaskCompletionSource();
        vm.Unlock.ShowOpen(FilePath);
        Unlock(vm);
        Assert.True(vm.IsUnlocked);
        Assert.Equal("Acme", Assert.Single(vm.RootNodes).Name);
        Assert.Equal(ServerState.Refreshing, vm.ServerStatus!.State);
        Assert.False(vm.RefreshServerCommand.CanExecute(null));

        _server.Hold.SetResult();
        Wait(vm.RefreshTask);
        Assert.Equal(2, vm.RootNodes.Count);
        Assert.True(vm.RefreshServerCommand.CanExecute(null));
    });

    [Fact]
    public void Background_refresh_runs_at_most_every_five_minutes() => WpfApp.Run(() =>
    {
        var vm = Linked();
        Wait(vm.RefreshServerIfDueAsync());
        _clock.Now += TimeSpan.FromMinutes(4.9);
        Wait(vm.RefreshServerIfDueAsync());
        Assert.Equal(1, _server.Reads);
        _clock.Now += TimeSpan.FromMinutes(0.1);
        Wait(vm.RefreshServerIfDueAsync());
        Wait(vm.RefreshServerIfDueAsync());
        Assert.Equal(2, _server.Reads);
        Assert.Equal("\"1\"", _server.LastETag);
        Assert.Equal(_clock.Now, vm.CurrentDocument!.Server!.LastRefreshUtc);
    });

    [Fact]
    public void Risky_change_is_only_applied_after_a_yes() => WpfApp.Run(() =>
    {
        var vm = Linked();
        FillAccount(vm);
        ChangeServer(m => Srv01(m).Address = "203.0.113.9");

        Tick(vm);   // in the background: no window, only the status bar
        Assert.Empty(_dialogs.Updates);
        Assert.Equal(ServerState.ChangesWaiting, vm.ServerStatus!.State);

        _dialogs.ApplyUpdates = false;
        Wait(vm.RefreshServerCommand.ExecuteAsync(null));
        Assert.True(Assert.Single(_dialogs.Updates).NeedsReview);
        Assert.Equal("srv01.acme.example", Srv01(vm.CurrentDocument!).Address);
        Assert.Equal(ServerState.ChangesWaiting, vm.ServerStatus.State);

        Tick(vm);
        Assert.Single(_dialogs.Updates);
        Assert.Equal("srv01.acme.example", Srv01(OnDisk(FilePath)).Address);

        // Not after a lock and unlock either.
        Assert.True(Wait(vm.AutoLockAsync()));
        Unlock(vm);
        Wait(vm.RefreshTask);
        Assert.Single(_dialogs.Updates);

        _dialogs.ApplyUpdates = true;
        Wait(vm.RefreshServerCommand.ExecuteAsync(null));
        Assert.Equal(2, _dialogs.Updates.Count);
        Assert.Equal("203.0.113.9", Srv01(OnDisk(FilePath)).Address);
        Assert.Equal(ServerState.UpToDate, vm.ServerStatus!.State);
    });

    [Fact]
    public void Risky_change_is_offered_when_the_file_is_opened() => WpfApp.Run(() =>
    {
        FillAccount(Linked());
        ChangeServer(m => Srv01(m).Address = "203.0.113.9");
        _clock.Now += TimeSpan.FromHours(1);
        var vm = NewVm();
        vm.Unlock.ShowOpen(FilePath);
        Unlock(vm);
        Wait(vm.RefreshTask);
        Assert.Single(_dialogs.Updates);
        Assert.Equal("203.0.113.9", Srv01(vm.CurrentDocument!).Address);
    });

    [Theory]
    [InlineData(ServerError.Unreachable)]
    [InlineData(ServerError.Unavailable)]
    public void Offline_keeps_everything_usable(ServerError error) => WpfApp.Run(() =>
    {
        var vm = Linked();
        FillAccount(vm);
        _server.InfoError = error;
        Tick(vm);
        Assert.Equal(ServerState.Offline, vm.ServerStatus!.State);
        Assert.Empty(_dialogs.Alerts);
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        Assert.Equal("own-pw", Assert.Single(_sessions.Created).Request.Credential!.Password);

        _server.InfoError = null;
        Wait(vm.RefreshServerCommand.ExecuteAsync(null));
        Assert.Equal(ServerState.UpToDate, vm.ServerStatus.State);
    });

    [Fact]
    public void Sign_in_window_only_after_a_click() => WpfApp.Run(() =>
    {
        var vm = Linked();
        _server.CanSignInSilently = false;
        Tick(vm);
        Wait(vm.RefreshServerCommand.ExecuteAsync(null));
        Assert.Single(_server.SignIns);   // from linking
        Assert.Equal(ServerState.SignInNeeded, vm.ServerStatus!.State);
        Assert.True(vm.ServerStatus.ShowSignIn);
        Assert.Single(vm.RootNodes);

        Wait(vm.SignInServerCommand.ExecuteAsync(null));
        Assert.Equal(2, _server.SignIns.Count);
        Assert.Equal(ServerState.UpToDate, vm.ServerStatus.State);
    });

    [Fact]
    public void A_file_from_someone_else_sends_no_token_before_a_yes() => WpfApp.Run(() =>
    {
        Linked();
        _clock.Now += TimeSpan.FromHours(1);
        _server.Approved = new(TestDocs.TempSettings());   // another PC
        var vm = NewVm();
        vm.Unlock.ShowOpen(FilePath);
        Unlock(vm);
        Wait(vm.RefreshTask);
        Assert.Equal(ServerState.SignInNeeded, vm.ServerStatus!.State);
        Assert.Equal((0, 1, 1), (_server.SilentSignIns, _server.SignIns.Count, _server.Reads));

        _dialogs.Answer = DialogChoice.Cancel;
        Wait(vm.SignInServerCommand.ExecuteAsync(null));
        Assert.Contains(FakeServer.Url, Assert.Single(_dialogs.Questions));
        Assert.Single(_server.SignIns);

        _dialogs.Answer = DialogChoice.Primary;
        Wait(vm.SignInServerCommand.ExecuteAsync(null));
        Assert.Equal(ServerState.UpToDate, vm.ServerStatus.State);
        Tick(vm);
        Assert.Equal(1, _server.SilentSignIns);
        Assert.Equal(2, _dialogs.Questions.Count);
    });

    [Fact]
    public void Changed_identity_stops_without_signing_in() => WpfApp.Run(() =>
    {
        var vm = Linked();
        var signIns = _server.SilentSignIns;
        _server.CurrentInfo = FakeServer.Info(tenant: "33333333-3333-4333-8333-333333333333");
        Wait(vm.RefreshServerCommand.ExecuteAsync(null));
        Assert.Equal(ServerState.WrongServer, vm.ServerStatus!.State);
        Assert.False(vm.ServerStatus.ShowSignIn);
        Assert.Equal(Loc.Get("Server_ErrorNotSameServer"), Assert.Single(_dialogs.Alerts));
        Assert.Equal((signIns, 1, 1), (_server.SilentSignIns, _server.SignIns.Count, _server.Reads));
        Assert.Single(vm.RootNodes);
    });

    [Fact]
    public void Another_connection_list_is_refused() => WpfApp.Run(() =>
    {
        var vm = Linked();
        ChangeServer(m => m.DocumentId = Guid.NewGuid());
        Wait(vm.RefreshServerCommand.ExecuteAsync(null));
        Assert.Equal(ServerState.WrongServer, vm.ServerStatus!.State);
        Assert.Single(vm.RootNodes);
    });

    [Fact]
    public void Crafted_list_changes_nothing() => WpfApp.Run(() =>
    {
        var vm = Linked();
        ChangeServer(m => m.Root.Folders.Add(new Folder { Id = m.Root.Folders[0].Id, Name = "Twice" }));
        Wait(vm.RefreshServerCommand.ExecuteAsync(null));
        Assert.Equal(ServerState.Offline, vm.ServerStatus!.State);
        Assert.Equal("Acme", Assert.Single(vm.RootNodes).Name);
    });

    [Fact]
    public void Lost_access_is_told_and_empties_the_tree_but_not_the_vault() => WpfApp.Run(() =>
    {
        var vm = Linked();
        FillAccount(vm);
        _server.TreeError = ServerError.NoAccess;
        Tick(vm);
        Assert.Contains(FakeServer.User, Assert.Single(_dialogs.Alerts));
        Assert.Empty(vm.RootNodes);
        Assert.Equal(ServerState.NoAccess, vm.ServerStatus!.State);
        var doc = OnDisk(FilePath);
        Assert.Empty(doc.Root.Folders);
        Assert.Equal("own-pw", Assert.Single(doc.Vault).Password);

        Tick(vm);
        Assert.Single(_dialogs.Alerts);   // told once

        // Access is back with the same list: the server must send it again. Own accounts are used there, so it is reviewed.
        _server.TreeError = null;
        Wait(vm.SignInServerCommand.ExecuteAsync(null));
        Assert.True(_server.SignIns[^1]);   // another account can be chosen
        Assert.Single(_dialogs.Updates);
        Assert.Single(vm.RootNodes);
    });

    // ---------------- in between ----------------

    [Fact]
    public void Answer_that_arrives_after_locking_is_dropped() => WpfApp.Run(() =>
    {
        var vm = Linked();
        var before = File.ReadAllBytes(FilePath);
        ChangeServer(m => m.Root.Folders.Clear());
        _server.Hold = new TaskCompletionSource();
        var refresh = vm.RefreshServerCommand.ExecuteAsync(null);
        Assert.True(Wait(vm.AutoLockAsync()));
        _server.Hold.SetResult();
        Wait(refresh);
        Assert.True(vm.IsLocked);
        Assert.Null(vm.ServerStatus);
        Assert.Empty(vm.RootNodes);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    });

    [Fact]
    public void Answer_for_one_file_never_reaches_another() => WpfApp.Run(() =>
    {
        var vm = Linked();
        ChangeServer(m => m.Root.Folders.Clear());
        _server.Hold = new TaskCompletionSource();
        var refresh = vm.RefreshServerCommand.ExecuteAsync(null);
        Assert.True(Wait(vm.AutoLockAsync()));
        Unlock(vm);   // the same file, opened again: still another document
        var opened = vm.RefreshTask;
        _server.Hold.SetResult();
        Wait(refresh);
        Wait(opened);
        Assert.True(vm.IsUnlocked);
        Assert.False(vm.IsDirty);
    });

    [Fact]
    public void Locking_during_the_overview_is_not_a_no() => WpfApp.Run(() =>
    {
        var vm = Linked();
        FillAccount(vm);
        ChangeServer(m => Srv01(m).Address = "203.0.113.9");
        Task<bool>? locking = null;
        _dialogs.DuringUpdate = () => locking = vm.AutoLockAsync();
        Wait(vm.RefreshServerCommand.ExecuteAsync(null));
        Assert.True(Wait(locking!));
        Assert.Equal("srv01.acme.example", Srv01(OnDisk(FilePath)).Address);

        _dialogs.DuringUpdate = null;
        _clock.Now += TimeSpan.FromHours(1);
        Unlock(vm);
        Wait(vm.RefreshTask);
        Assert.Equal(2, _dialogs.Updates.Count);   // offered again
    });

    [Fact]
    public void Nothing_changes_while_a_dialog_is_open() => WpfApp.Run(() =>
    {
        var vm = Linked();
        ChangeServer(m => m.Root.Folders.Add(new Folder { Name = "Lab" }));
        _dialogs.Open = true;
        _clock.Now += MainViewModel.RefreshInterval;
        var refresh = vm.RefreshServerIfDueAsync();
        Wait(Task.Delay(600));
        Assert.Single(vm.RootNodes);
        _dialogs.Open = false;
        Wait(refresh);
        Assert.Equal(2, vm.RootNodes.Count);
    });

    [Fact]
    public void Unsaved_edits_survive_and_stay_unsaved() => WpfApp.Run(() =>
    {
        var vm = Linked();
        Assert.Single(vm.Vault!.Items).Password = "typed";
        ChangeServer(m => m.Root.Folders.Add(new Folder { Name = "Lab" }));
        Tick(vm);
        Assert.Equal(2, vm.RootNodes.Count);
        Assert.Equal("typed", Assert.Single(vm.Vault.Items).Password);
        Assert.True(vm.IsDirty);
        Assert.False(Assert.Single(OnDisk(FilePath).Vault).HasSecret);
        Wait(vm.SaveCommand.ExecuteAsync(null));
        Assert.Equal(2, OnDisk(FilePath).Root.Folders.Count);
    });

    [Fact]
    public void Edit_during_a_save_is_still_unsaved() => WpfApp.Run(() =>
    {
        var vm = Linked();
        vm.MarkDirty();
        var saving = vm.SaveCommand.ExecuteAsync(null);
        vm.MarkDirty();
        Wait(saving);
        Assert.True(vm.IsDirty);
    });

    [Fact]
    public void Wrong_current_password_says_so() => WpfApp.Run(() =>
    {
        var vm = Linked();
        _dialogs.NewPassword = ("not this one", "another long password");
        Wait(vm.ChangeMasterPasswordCommand.ExecuteAsync(null));
        Assert.Equal(Loc.Get("ChangePassword_WrongCurrent"), Assert.Single(_dialogs.Alerts));
        Assert.False(vm.IsSaving);
        OnDisk(FilePath);   // still opens with the old password
    });

    [Fact]
    public void Locking_waits_for_the_save_of_a_refresh() => WpfApp.Run(() =>
    {
        var vm = Linked();
        ChangeServer(m => m.Root.Folders.Add(new Folder { Name = "Lab" }));
        Task? locking = null;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.IsSaving) && vm.IsSaving) locking ??= vm.LockCommand.ExecuteAsync(null);
        };
        Tick(vm);
        Wait(locking!);
        Assert.True(vm.IsLocked);
        Assert.Equal(2, OnDisk(FilePath).Root.Folders.Count);   // readable with the same password
    });

    // ---------------- read-only ----------------

    [Fact]
    public void Folders_and_hosts_of_the_server_are_read_only() => WpfApp.Run(() =>
    {
        var vm = Linked();
        var host = vm.RootNodes[0].Children[0];
        vm.SelectedNode = host;
        foreach (var command in new System.Windows.Input.ICommand[]
                 { vm.NewFolderCommand, vm.NewHostCommand, vm.RenameCommand, vm.DeleteCommand, vm.ImportFromMasterCommand })
        {
            Assert.False(command.CanExecute(null));
            _dialogs.Alerts.Clear();
            command.Execute(null);   // shortcut keys do not ask CanExecute
            Assert.Contains("Acme Conduit", Assert.Single(_dialogs.Alerts));
        }
        Assert.False(host.IsEditing);
        Assert.False(vm.IsDirty);
        Assert.Single(vm.CurrentDocument!.EnumerateHosts());

        vm.PropertiesCommand.Execute(null);
        var props = _dialogs.Properties!;
        Assert.True(props.IsReadOnly);
        props.Address = "203.0.113.9";
        Assert.False(props.Apply());
        Assert.Equal("srv01.acme.example", host.Host!.Address);
    });

    [Fact]
    public void Account_names_come_from_the_server_the_rest_is_own() => WpfApp.Run(() =>
    {
        var vm = Linked();
        var vault = vm.Vault!;
        Assert.False(vault.AddCommand.CanExecute(null));
        Assert.False(vault.DeleteCommand.CanExecute(null));
        var item = Assert.Single(vault.Items);
        item.Name = "Mine";
        Assert.Equal("ADM Acme", item.Model.Name);
        Assert.False(vm.IsDirty);
        item.Username = "own";
        Assert.True(vm.IsDirty);
    });

    [Fact]
    public void Leftover_account_can_be_deleted() => WpfApp.Run(() =>
    {
        var vm = Linked();
        FillAccount(vm);
        ChangeServer(m => { m.Root.Folders.Clear(); m.Vault.Clear(); });
        Tick(vm);
        Assert.True(vm.Vault!.DeleteCommand.CanExecute(null));
        vm.Vault.DeleteCommand.Execute(null);
        Assert.Empty(vm.CurrentDocument!.Vault);
    });

    [Fact]
    public void First_connection_fills_the_account_and_the_gateway_account() => WpfApp.Run(() =>
    {
        var gateway = new Credential { Name = "Gateway Acme" };
        _server.Master.Vault.Add(gateway);
        _server.Master.Root.Folders[0].Gateway.UseConnectionCredentials = false;
        _server.Master.Root.Folders[0].Gateway.Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = gateway.Id };
        var vm = Linked();
        _dialogs.Credentials.Enqueue(new CredentialPromptResult(new Credential { Username = "own", Password = "a" }, SaveToVault: true));
        _dialogs.Credentials.Enqueue(new CredentialPromptResult(new Credential { Username = "gw", Password = "b" }, SaveToVault: true));
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));

        Assert.Equal(2, _dialogs.CredentialPrompts);
        Assert.Equal(("a", "b"), (vm.CurrentDocument!.Vault.Single(c => c.Name == "ADM Acme").Password, vm.CurrentDocument.FindVaultCredential(gateway.Id)!.Password));
        var request = Assert.Single(_sessions.Created).Request;
        Assert.Equal(("a", "b"), (request.Credential!.Password, request.GatewayCredential!.Password));

        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        Assert.Equal(2, _dialogs.CredentialPrompts);   // not again
        Assert.Equal(2, _dialogs.AccountChecks.Count);   // both accounts are now used from the vault
    });

    [Fact]
    public void A_filled_account_is_only_used_after_seeing_where_it_goes() => WpfApp.Run(() =>
    {
        _server.Master.Root.Folders[0].Gateway.Host = "gw.example.com";
        var vm = Linked();
        ChangeServer(m => m.Root.Folders[0].Hosts.Add(new HostEntry { Name = "new", Address = "203.0.113.9" }));
        Tick(vm);   // the account is still empty, so nothing is asked
        Assert.Empty(_dialogs.Updates);
        FillAccount(vm);

        _dialogs.UseAccounts = false;
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        Assert.Empty(_sessions.Created);
        var check = Assert.Single(_dialogs.AccountChecks);
        Assert.Contains(check.Rows, r => r.Address == "203.0.113.9:3389");
        Assert.Contains("gw.example.com:443", check.GatewaysText);

        _dialogs.UseAccounts = true;
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        Assert.Single(_sessions.Created);
        Assert.False(vm.IsDirty);
        Assert.Single(OnDisk(FilePath).Server!.CheckedAccounts);
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        Assert.Equal(2, _dialogs.AccountChecks.Count);   // once is enough

        // Emptied: new hosts come in without a review again, so filling it in asks again.
        Assert.Single(vm.Vault!.Items).Password = null;
        Wait(vm.SaveCommand.ExecuteAsync(null));
        ChangeServer(m => m.Root.Folders[0].Hosts.Add(new HostEntry { Name = "newer", Address = "203.0.113.10" }));
        Tick(vm);
        FillAccount(vm);
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        Assert.Equal(3, _dialogs.AccountChecks.Count);
    });

    [Fact]
    public void A_file_that_says_an_empty_account_was_accepted_is_not_believed() => WpfApp.Run(() =>
    {
        var vm = Linked();
        vm.CurrentDocument!.Server!.CheckedAccounts.Add(vm.CurrentDocument.Vault[0].Id);
        vm.MarkDirty();
        Wait(vm.SaveCommand.ExecuteAsync(null));
        Assert.True(Wait(vm.AutoLockAsync()));
        Unlock(vm);
        Assert.Empty(vm.CurrentDocument!.Server!.CheckedAccounts);
    });

    [Fact]
    public void An_open_vnc_tab_does_not_get_an_account_that_is_filled_in_later() => WpfApp.Run(() =>
    {
        _server.Master.Root.Folders[0].Hosts[0].Protocol = Protocol.Vnc;
        var vm = Linked();
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        FillAccount(vm);
        var request = Assert.Single(_sessions.Created).Request;
        Assert.False(request.Credential!.HasSecret);

        // The tab may offer to save a VNC password, but not over the account that was filled in since.
        request.SaveCredential!(new Credential { Password = "vnc-pw" });
        Assert.Equal("own-pw", vm.CurrentDocument!.Vault[0].Password);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Connect_all_asks_once_about_the_account(bool accept) => WpfApp.Run(() =>
    {
        _server.Master.Root.Folders[0].Hosts.Add(new HostEntry { Name = "srv03", Address = "srv03.acme.example" });
        var vm = Linked();
        FillAccount(vm);
        _dialogs.UseAccounts = accept;
        var hosts = vm.CurrentDocument!.EnumerateHosts().Select(h => h.Host.Id).ToList();
        vm.CurrentDocument!.Groups.Add(new ConnectionGroup { Name = "All", HostIds = hosts });
        vm.MarkDirty();
        Wait(vm.SaveCommand.ExecuteAsync(null));
        Assert.True(Wait(vm.AutoLockAsync()));
        Unlock(vm);
        vm.ShowGroupCommand.Execute(Assert.Single(vm.Groups));
        Wait(vm.ConnectGroupCommand.ExecuteAsync(null));

        Assert.Single(_dialogs.AccountChecks);
        Assert.Equal(accept ? hosts.Count : 0, _sessions.Created.Count);
        Assert.All(vm.Sessions, t => Assert.Equal(vm.Groups[0].Id, t.GroupId));
    });

    [Fact]
    public void Unusual_addresses_come_first_in_the_account_list() => WpfApp.Run(() =>
    {
        WpfApp.Use(ThemeService.Dark, "en");
        var doc = _server.Master;
        doc.Root.Folders[0].Hosts.Add(new HostEntry { Name = "odd", Address = "srv02.evil.example" });
        doc.Root.Folders[0].Hosts.Add(new HostEntry { Name = "srv03", Address = "srv03.acme.example" });
        var vm = new AccountCheckViewModel(doc.Vault[0], Conduit.Core.Resolution.AccountDestinations.Of(doc, doc.Vault[0].Id));
        Assert.Equal(["odd", "srv01", "srv03"], vm.Rows.Select(r => r.Name));
    });

    [Fact]
    public void Locking_while_the_account_question_is_open_uses_nothing() => WpfApp.Run(() =>
    {
        var vm = Linked();
        FillAccount(vm);
        Task<bool>? locking = null;
        _dialogs.DuringAccount = () => locking = vm.AutoLockAsync();
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        Assert.True(Wait(locking!));
        Assert.Empty(_sessions.Created);
        Assert.Empty(OnDisk(FilePath).Server!.CheckedAccounts);
    });

    [Fact]
    public void Gateway_with_the_same_account_asks_once() => WpfApp.Run(() =>
    {
        var folder = _server.Master.Root.Folders[0];
        folder.Gateway.UseConnectionCredentials = false;
        folder.Gateway.Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = folder.Credentials.VaultId };
        var vm = Linked();
        _dialogs.Credentials.Enqueue(new CredentialPromptResult(new Credential { Username = "own", Password = "a" }, SaveToVault: true));
        Wait(vm.ConnectAsync(vm.RootNodes[0].Children[0]));
        Assert.Equal(1, _dialogs.CredentialPrompts);
        Assert.Contains(folder.Gateway.Host!, Assert.Single(_dialogs.CredentialMessages));   // the account goes there too
        Assert.Equal("a", Assert.Single(_sessions.Created).Request.GatewayCredential!.Password);
    });

    [Fact]
    public void File_without_a_server_works_as_before() => WpfApp.Run(() =>
    {
        var vm = NewVm();
        vm.Unlock.ShowCreate(Path.Combine(_dir, "own.cdx"));
        ChoosePassword(vm);
        Assert.False(vm.IsLinked);
        Assert.Null(vm.ReadOnlyText);
        Assert.True(vm.NewFolderCommand.CanExecute(null));
        Assert.True(vm.ImportFromMasterCommand.CanExecute(null));
        Assert.False(vm.RefreshServerCommand.CanExecute(null));
        Tick(vm);
        Assert.Equal(0, _server.Reads);
    });
}
