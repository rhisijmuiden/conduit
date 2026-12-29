using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views;
using Conduit.App.Views.Dialogs;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Microsoft.Win32;
using static Conduit.App.Tests.BehaviourTests;

namespace Conduit.App.Tests;

public sealed class AutoLockTests : IDisposable
{
    private const string Password = "correct horse";
    private readonly string _dir = Directory.CreateTempSubdirectory("conduit-tests").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ---------------- when ----------------

    private sealed class Clock
    {
        public AppSettingsService Settings { get; } = TestDocs.TempSettings();
        public TimeSpan Idle { get; set; }
        public bool CanLock { get; set; } = true;
        public int Attempts { get; private set; }
        public int Failures { get; private set; }
        public AutoLockService Service { get; }

        public Clock() => Service = new AutoLockService(Settings, () => { Attempts++; return Task.FromResult(CanLock); }, () => Failures++, () => Idle);
    }

    [Fact]
    public void Defaults_are_on()
    {
        var settings = TestDocs.TempSettings().Current;
        Assert.True(settings.LockWithWindows);
        Assert.Equal(15, settings.LockAfterIdleMinutes);
    }

    [Fact]
    public async Task Locks_after_the_idle_time()
    {
        var c = new Clock { Idle = TimeSpan.FromMinutes(14.9) };
        await c.Service.CheckAsync();
        Assert.Equal(0, c.Attempts);

        c.Idle = TimeSpan.FromMinutes(15);
        await c.Service.CheckAsync();
        Assert.Equal(1, c.Attempts);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task Never_locks_on_idle_when_switched_off(int minutes)
    {
        var c = new Clock { Idle = TimeSpan.FromDays(2) };
        c.Settings.Current.LockAfterIdleMinutes = minutes;
        await c.Service.CheckAsync();
        Assert.Equal(0, c.Attempts);
    }

    [Fact]
    public async Task Locks_with_windows_unless_switched_off()
    {
        var c = new Clock();
        await c.Service.OnSessionSwitchAsync(SessionSwitchReason.SessionLock);
        Assert.Equal(1, c.Attempts);
        await c.Service.OnSessionSwitchAsync(SessionSwitchReason.SessionUnlock);
        Assert.Equal(1, c.Attempts);

        c.Settings.Current.LockWithWindows = false;
        await c.Service.OnSessionSwitchAsync(SessionSwitchReason.SessionLock);
        Assert.Equal(1, c.Attempts);
    }

    [Fact]
    public async Task Failed_lock_is_retried_while_away_and_reported_on_return()
    {
        var c = new Clock { CanLock = false };
        await c.Service.OnSessionSwitchAsync(SessionSwitchReason.SessionLock);
        await c.Service.CheckAsync();   // Windows is still locked
        Assert.Equal(2, c.Attempts);
        Assert.Equal(0, c.Failures);

        await c.Service.OnSessionSwitchAsync(SessionSwitchReason.SessionUnlock);
        await c.Service.CheckAsync();
        await c.Service.CheckAsync();
        Assert.Equal(2, c.Attempts);
        Assert.Equal(1, c.Failures);
    }

    // ---------------- what ----------------

    private sealed class FakeSession(SessionConnectRequest request) : ISessionView
    {
        private readonly Border _view = new();
        public string Title => request.Connection.Host.Name;
        public Protocol Protocol => Protocol.Ssh;
        public SessionState State { get; set; } = SessionState.Idle;
        public string? LastError => null;
        public FrameworkElement View => _view;
        public bool Disposed { get; private set; }
        public event EventHandler? StateChanged;

        public Task ConnectAsync(SessionConnectRequest r, CancellationToken ct = default)
        {
            State = SessionState.Connected;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public void Disconnect() => State = SessionState.Disconnected;

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeSessions : ISessionFactory
    {
        public List<FakeSession> Created { get; } = [];

        public ISessionView Create(SessionConnectRequest request)
        {
            var s = new FakeSession(request);
            Created.Add(s);
            return s;
        }
    }

    private static SecureString Secure(string text)
    {
        var s = new SecureString();
        foreach (var c in text) s.AppendChar(c);
        return s;
    }

    private (MainViewModel Vm, FakeSessions Sessions, string Path) OpenFileWithSession()
    {
        WpfApp.Use(ThemeService.Dark, "en");
        var sessions = new FakeSessions();
        var path = System.IO.Path.Combine(_dir, "test.cdx");
        var vm = new MainViewModel(TestDocs.TempSettings(), new DialogService(), sessions, new FakeUpdates(), FakeServer.Services());
        Create(vm, path);
        var host = new HostEntry
        {
            Name = "srv01", Address = "srv01", Protocol = Protocol.Ssh,
            Credentials = new CredentialRef { Mode = CredentialMode.Custom, Inline = new Credential { Username = "root", Password = "pw" } },
        };
        vm.CurrentDocument!.Root.Hosts.Add(host);
        vm.MarkDirty();
        Wait(vm.ConnectAsync(TreeNodeViewModel.ForHost(host, null)));
        Assert.Single(vm.Sessions);
        return (vm, sessions, path);
    }

    private static void Create(MainViewModel vm, string path)
    {
        vm.Unlock.ShowCreate(path);
        using var pw = Secure(Password);
        Wait(vm.Unlock.CreateAsync(pw, pw));
        Assert.True(vm.IsUnlocked, vm.Unlock.ErrorText);
    }

    private static void Unlock(MainViewModel vm)
    {
        using var pw = Secure(Password);
        Wait(vm.Unlock.UnlockAsync(pw));
        Assert.True(vm.IsUnlocked, vm.Unlock.ErrorText);
    }

    [Fact]
    public void Saves_forgets_the_file_and_keeps_the_session()
    {
        WpfApp.Run(() =>
        {
            var (vm, sessions, _) = OpenFileWithSession();
            vm.QuickQuery = "srv";
            Assert.True(vm.IsQuickOpen);

            Assert.True(Wait(vm.AutoLockAsync()));
            Assert.True(vm.IsLocked);
            Assert.Null(vm.CurrentDocument);
            Assert.Null(vm.Vault);
            Assert.Empty(vm.RootNodes);
            Assert.False(vm.IsQuickOpen);
            Assert.Empty(vm.QuickResults);
            Assert.Contains("1 open session", vm.Unlock.NoticeText);
            Assert.False(sessions.Created[0].Disposed);
            Assert.Equal(SessionState.Connected, sessions.Created[0].State);

            vm.CloseSessionCommand.Execute(null);   // Ctrl+W on the lock screen
            Assert.Single(vm.Sessions);

            Unlock(vm);
            Assert.Equal("srv01", Assert.Single(vm.CurrentDocument!.Root.Hosts).Name);   // the unsaved host was saved
            Assert.Same(sessions.Created[0], Assert.Single(vm.Sessions).Session);
            Assert.True(Assert.Single(vm.RootNodes).IsConnected);
        });
    }

    [Fact]
    public void Another_file_does_not_give_access_to_the_sessions()
    {
        WpfApp.Run(() =>
        {
            var (vm, sessions, path) = OpenFileWithSession();
            Assert.True(Wait(vm.AutoLockAsync()));

            Create(vm, System.IO.Path.Combine(_dir, "mine.cdx"));
            Assert.Empty(vm.Sessions);
            Assert.True(sessions.Created[0].Disposed);
        });
    }

    [Fact]
    public void Replacing_the_file_on_disk_does_not_give_access_to_the_sessions()
    {
        WpfApp.Run(() =>
        {
            var (vm, sessions, path) = OpenFileWithSession();
            Assert.True(Wait(vm.AutoLockAsync()));
            Create(vm, path);   // same path, other document
            Assert.True(sessions.Created[0].Disposed);
            Assert.Empty(vm.Sessions);
        });
    }

    [Fact]
    public void Session_that_is_still_signing_in_is_stopped()
    {
        WpfApp.Run(() =>
        {
            var (vm, sessions, _) = OpenFileWithSession();
            sessions.Created[0].State = SessionState.Connecting;
            Assert.True(Wait(vm.AutoLockAsync()));
            Assert.Equal(SessionState.Disconnected, sessions.Created[0].State);
        });
    }

    [Fact]
    public void Open_dialogs_are_cancelled()
    {
        WpfApp.Run(() =>
        {
            var (vm, _, _) = OpenFileWithSession();
            var dialog = new MessageDialog("Title", "Message", "OK", null, "Cancel", danger: false) { ShowActivated = false };
            Task<bool>? locking = null;
            dialog.Loaded += (_, _) => dialog.Dispatcher.InvokeAsync(() => { locking = vm.AutoLockAsync(); });
            dialog.ShowDialog();   // only returns because the lock closes it
            Assert.Equal(DialogChoice.Cancel, dialog.Choice);
            Assert.True(Wait(locking!));
            Assert.True(vm.IsLocked);
        });
    }

    [Fact]
    public void File_that_cannot_be_saved_stays_open()
    {
        WpfApp.Run(() =>
        {
            var (vm, _, path) = OpenFileWithSession();
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.False(Wait(vm.AutoLockAsync()));   // and no alert: nobody is there to close it
            Assert.True(vm.IsUnlocked);
            Assert.True(vm.IsDirty);
            Assert.True(Wait(vm.AutoLockAsync()));
        });
    }

    [Fact]
    public void Content_is_collapsed_while_locked()
    {
        // RDP and terminal windows are native: anything visible would be drawn over the lock screen.
        WpfApp.Run(() =>
        {
            var (vm, sessions, _) = OpenFileWithSession();
            var window = new MainWindow(vm);   // never shown
            window.ApplyTemplate();
            var tabs = (FrameworkElement)window.FindName("TabStrip");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Assert.True(Ancestors(tabs).All(e => e.Visibility == Visibility.Visible));

            Assert.True(Wait(vm.AutoLockAsync()));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Assert.Contains(Ancestors(tabs), e => e.Visibility == Visibility.Collapsed);
        });
    }

    private static IEnumerable<FrameworkElement> Ancestors(FrameworkElement e)
    {
        for (var p = e; p is not null and not Window; p = p.Parent as FrameworkElement) yield return p;
    }

    // ---------------- settings ----------------

    [Fact]
    public void Settings_page_stores_the_choice()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var settings = TestDocs.TempSettings();
            settings.Current.LockAfterIdleMinutes = 7;   // typed by hand
            var vm = new SettingsViewModel(settings, new FakeUpdates(), () => { });
            Assert.Equal([5, 7, 15, 30, 60, 0], vm.IdleLockOptions.Select(o => o.Minutes));
            Assert.Equal("After 7 minutes", vm.IdleLock.Text);

            vm.IdleLock = vm.IdleLockOptions[^1];
            vm.LockWithWindows = false;
            var saved = new AppSettingsService(settings.FilePath).Current;
            Assert.Equal(0, saved.LockAfterIdleMinutes);
            Assert.False(saved.LockWithWindows);
        });
    }
}
