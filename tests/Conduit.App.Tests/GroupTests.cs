using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using static Conduit.App.Tests.BehaviourTests;

namespace Conduit.App.Tests;

public sealed class GroupTests : IDisposable
{
    private const string Password = "correct horse";
    private readonly string _dir = Directory.CreateTempSubdirectory("conduit-tests").FullName;
    private readonly FakeSessions _sessions = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class FakeSession(SessionConnectRequest request) : ISessionView
    {
        public string Title => request.Connection.Host.Name;
        public Protocol Protocol => Protocol.Ssh;
        public SessionState State { get; private set; }
        public string? LastError => null;
        public FrameworkElement View { get; } = new Border();
        public int Unloads { get; private set; }
        public event EventHandler? StateChanged;

        public Task ConnectAsync(SessionConnectRequest r, CancellationToken ct = default)
        {
            View.Unloaded += (_, _) => Unloads++;
            State = SessionState.Connected;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        public void Disconnect() => State = SessionState.Disconnected;

        public void Dispose() { }
    }

    private sealed class FakeSessions : ISessionFactory
    {
        public List<FakeSession> Created { get; } = [];
        public Action? OnCreate { get; set; }

        public ISessionView Create(SessionConnectRequest request)
        {
            OnCreate?.Invoke();
            Created.Add(new FakeSession(request));
            return Created[^1];
        }
    }

    private static SecureString Secure(string text)
    {
        var s = new SecureString();
        foreach (var c in text) s.AppendChar(c);
        return s;
    }

    /// <summary>Hosts app, db, web and other; group "Webshop" = app + db, group "Site" = web + db.</summary>
    private MainViewModel Open()
    {
        WpfApp.Use(ThemeService.Dark, "en");
        var vm = new MainViewModel(TestDocs.TempSettings(), new DialogService(), _sessions, new FakeUpdates(), FakeServer.Services());
        vm.Unlock.ShowCreate(Path.Combine(_dir, "test.cdx"));
        using (var pw = Secure(Password)) Wait(vm.Unlock.CreateAsync(pw, pw));
        var doc = vm.CurrentDocument!;
        foreach (var name in new[] { "app", "db", "web", "other" })
            doc.Root.Hosts.Add(new HostEntry
            {
                Name = name, Address = name, Protocol = Protocol.Ssh,
                Credentials = new CredentialRef { Mode = CredentialMode.Custom, Inline = new Credential { Username = "root", Password = "pw" } },
            });
        Guid Id(string name) => doc.Root.Hosts.Single(h => h.Name == name).Id;
        doc.Groups.Add(new ConnectionGroup { Name = "Webshop", HostIds = [Id("app"), Id("db")] });
        doc.Groups.Add(new ConnectionGroup { Name = "Site", HostIds = [Id("web"), Id("db")] });
        vm.MarkDirty();
        Relock(vm);
        return vm;
    }

    /// <summary>Saves, locks and opens the file again.</summary>
    private static void Relock(MainViewModel vm)
    {
        Assert.True(Wait(vm.AutoLockAsync()));
        using var pw = Secure(Password);
        Wait(vm.Unlock.UnlockAsync(pw));
        Assert.True(vm.IsUnlocked, vm.Unlock.ErrorText);
    }

    private static TreeNodeViewModel Node(MainViewModel vm, string name) => vm.RootNodes.Single(n => n.Name == name);

    private static GroupViewModel Group(MainViewModel vm, string name) => vm.Groups.Single(g => g.Name == name);

    private static void Click(MainViewModel vm, string host) =>
        Wait(vm.OpenGroupHostCommand.ExecuteAsync(vm.OpenGroup!.Hosts.Single(h => h.Node.Name == host)));

    private static string Strip(MainViewModel vm) =>
        string.Join(" ", vm.Tabs.Select(t => (t.IsFirstInGroup ? $"[{t.GroupName}] " : "") + t.Title));

    [Fact]
    public void Opening_a_group_shows_its_connections_without_connecting()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Assert.Equal(["app", "db"], vm.OpenGroup!.Hosts.Select(h => h.Node.Name));
            Assert.Empty(vm.Sessions);
            Assert.True(vm.OpenGroup.CanConnectAll);
        });
    }

    [Fact]
    public void Clicking_connects_once_and_then_switches()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Click(vm, "app");
            Click(vm, "db");
            Assert.Equal("db", vm.ActiveSession!.Title);
            Click(vm, "app");
            Assert.Equal("app", vm.ActiveSession!.Title);
            Assert.Equal(2, vm.Sessions.Count);
            Assert.Equal("2 of 2 connected", vm.OpenGroup!.StatusText);
            Assert.Equal([true, false], vm.OpenGroup.Hosts.Select(h => h.IsCurrent));
        });
    }

    [Fact]
    public void Tabs_are_kept_together_per_group()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Click(vm, "app");
            Wait(vm.ConnectAsync(Node(vm, "other")));
            Wait(vm.ConnectAsync(Node(vm, "web")));
            Wait(vm.ConnectAsync(Node(vm, "db")));   // from the tree, but part of the open group
            Assert.Equal("other web [Webshop] app db", Strip(vm));

            vm.ShowGroupCommand.Execute(Group(vm, "Site"));   // web joins, db stays where it was opened
            Assert.Equal("other [Webshop] app db [Site] web", Strip(vm));
            Assert.Equal("web", vm.ActiveSession!.Title);

            Click(vm, "db");   // used from the other group now, not connected twice
            Assert.Equal("other [Webshop] app [Site] web db", Strip(vm));
            Assert.Equal(4, vm.Sessions.Count);

            vm.NextSessionCommand.Execute(null);
            Assert.Equal("other", vm.ActiveSession!.Title);
        });
    }

    [Fact]
    public void Bar_follows_the_tabs_and_comes_back_to_the_last_session()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Click(vm, "app");
            Click(vm, "db");
            vm.ShowGroupCommand.Execute(Group(vm, "Site"));
            Click(vm, "web");
            vm.ActivateSessionCommand.Execute(vm.Tabs.First(t => t.Title == "app"));
            Assert.Equal("Webshop", vm.OpenGroup!.Name);

            vm.ActivateSessionCommand.Execute(vm.Tabs.First(t => t.Title == "web"));
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Assert.Equal("app", vm.ActiveSession!.Title);

            vm.CloseGroupBarCommand.Execute(null);
            vm.ActivateSessionCommand.Execute(vm.Tabs.First(t => t.Title == "web"));
            Assert.Null(vm.OpenGroup);   // closed by the user: stays closed
        });
    }

    [Fact]
    public void Connect_all_only_opens_what_is_missing()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            Wait(vm.ConnectAsync(Node(vm, "db")));
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Wait(vm.ConnectGroupCommand.ExecuteAsync(null));
            Assert.Equal("[Webshop] db app", Strip(vm));
            Assert.Equal("app", vm.ActiveSession!.Title);
            Assert.False(vm.OpenGroup!.CanConnectAll);
        });
    }

    [Fact]
    public void Connect_all_asks_before_a_password_saved_along_the_way_goes_to_another_server()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            var doc = vm.CurrentDocument!;
            var slot = new Credential { Name = "Shared", Username = "adm" };
            doc.Vault.Add(slot);
            foreach (var h in doc.Root.Hosts)
            {
                h.Protocol = Protocol.Vnc;   // the session asks, not the shell
                h.Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = slot.Id };
            }
            _sessions.OnCreate = () => slot.Password = "typed and saved for app";
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));

            var asked = new List<string>();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) =>
            {
                if (Application.Current.Windows.OfType<Views.Dialogs.DialogWindow>().FirstOrDefault(w => w.IsVisible) is not { } dialog) return;
                asked.Add(dialog.GetType().Name);
                dialog.Close();   // cancel
            };
            timer.Start();
            try { Wait(vm.ConnectGroupCommand.ExecuteAsync(null)); }
            finally { timer.Stop(); }
            Assert.Equal(["MessageDialog"], asked);
            Assert.Equal("[Webshop] app", Strip(vm));
        });
    }

    [Fact]
    public void Closing_a_tab_goes_to_a_neighbour_in_the_group()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            Build(new MainWindow(vm));   // the real tab strip: it clears its selection when a tab goes
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Click(vm, "app");
            Click(vm, "db");
            vm.ShowGroupCommand.Execute(Group(vm, "Site"));
            Click(vm, "web");
            vm.ActivateSessionCommand.Execute(vm.Tabs.First(t => t.Title == "db"));
            vm.CloseSessionCommand.Execute(null);
            Assert.Equal("app", vm.ActiveSession!.Title);
            vm.CloseSessionCommand.Execute(null);
            Assert.Equal("web", vm.ActiveSession!.Title);
            Assert.Null(Group(vm, "Webshop").LastSession);   // it holds credentials
        });
    }

    [Fact]
    public void Regrouping_keeps_the_selected_tab_and_does_not_unload_the_sessions()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            var window = new MainWindow(vm) { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000 };
            window.Show();
            try
            {
                foreach (var name in new[] { "db", "other", "app" }) Wait(vm.ConnectAsync(Node(vm, name)));
                Settle();
                var strip = (ListBox)window.FindName("TabStrip");
                vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
                Settle();
                Assert.Equal("other [Webshop] db app", Strip(vm));
                Assert.Equal("app", vm.ActiveSession!.Title);
                Assert.Same(vm.ActiveSession, strip.SelectedItem);
                Assert.All(_sessions.Created, s => Assert.True(s.View.IsLoaded));
                Assert.All(_sessions.Created, s => Assert.Equal(0, s.Unloads));
                Assert.Equal([true], _sessions.Created.Where(s => s.View.IsVisible).Select(s => s.Title == "app"));
            }
            finally
            {
                window.Hide();
            }
        });
    }

    [Fact]
    public void Bar_is_above_the_session_and_scrolls_to_the_current_connection()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            var doc = vm.CurrentDocument!;
            var many = Enumerable.Range(1, 60).Select(i => new HostEntry
            {
                Name = $"server{i:00}", Address = "x", Protocol = Protocol.Ssh,
                Credentials = new CredentialRef { Mode = CredentialMode.Custom, Inline = new Credential { Username = "root", Password = "pw" } },
            }).ToList();
            doc.Root.Hosts.AddRange(many);
            doc.Groups.Add(new ConnectionGroup { Name = "Many", HostIds = [.. many.Select(h => h.Id)] });
            vm.MarkDirty();
            Relock(vm);
            var window = new MainWindow(vm) { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -5000, Width = 1200, Height = 700 };
            window.Show();
            try
            {
                var bar = (Views.GroupBar)window.FindName("GroupBar");
                var arrows = (FrameworkElement)bar.FindName("Arrows");
                var chips = (ItemsControl)bar.FindName("Chips");
                vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
                Click(vm, "app");
                Settle();
                Assert.True(bar.IsVisible);
                Assert.False(arrows.IsVisible);
                var view = _sessions.Created[0].View;
                Assert.Equal(bar.ActualHeight, view.TranslatePoint(default, bar).Y, 1.0);
                Assert.Equal(bar.ActualWidth, view.ActualWidth, 1.0);   // nothing next to the session any more

                vm.ShowGroupCommand.Execute(Group(vm, "Many"));
                Settle();
                Assert.True(arrows.IsVisible);
                Click(vm, "server60");
                Settle();
                var row = vm.OpenGroup!.Hosts[59];
                var chip = (FrameworkElement?)chips.ItemContainerGenerator.ContainerFromItem(row);
                Assert.NotNull(chip);
                Assert.InRange(chip.TranslatePoint(default, chips).X, 0, chips.ActualWidth - 20);
                Assert.True(chips.ItemContainerGenerator.ContainerFromIndex(0) is null);   // virtualized

                vm.CloseGroupBarCommand.Execute(null);
                Settle();
                Assert.False(bar.IsVisible);
            }
            finally
            {
                window.Hide();
            }
        });
    }

    [Fact]
    public void Auto_lock_brings_group_bar_and_grouped_sessions_back()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Click(vm, "app");
            Assert.True(Wait(vm.AutoLockAsync()));
            Assert.Empty(vm.Groups);
            Assert.Null(vm.OpenGroup);
            using (var pw = Secure(Password)) Wait(vm.Unlock.UnlockAsync(pw));
            Assert.Equal("Webshop", vm.OpenGroup!.Name);
            Assert.Equal("[Webshop] app", Strip(vm));
            Assert.Equal(SessionState.Connected, vm.OpenGroup.Hosts[0].State);
        });
    }

    [Fact]
    public void Taking_a_host_out_of_a_group_releases_its_session()
    {
        WpfApp.Run(() =>
        {
            var vm = Open();
            vm.ShowGroupCommand.Execute(Group(vm, "Webshop"));
            Click(vm, "app");
            Click(vm, "db");
            vm.SelectedNode = Node(vm, "app");
            Assert.True(Group(vm, "Webshop").ContainsSelected);
            Assert.False(Group(vm, "Site").ContainsSelected);
            vm.ToggleSelectedInGroupCommand.Execute(Group(vm, "Webshop"));
            Assert.False(Group(vm, "Webshop").ContainsSelected);
            Assert.Equal("app [Webshop] db", Strip(vm));
            Assert.Equal("Webshop", vm.OpenGroup!.Name);
            Assert.True(vm.IsDirty);
            vm.ToggleSelectedInGroupCommand.Execute(Group(vm, "Webshop"));
            Assert.Equal("[Webshop] app db", Strip(vm));
        });
    }

    [Fact]
    public void Group_dialog_changes_the_group_only_on_ok()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var doc = TestDocs.Sample();
            var srv01 = doc.Root.Folders[0].Hosts[0];
            var second = new HostEntry { Name = "sql01", Address = "10.0.0.9" };
            doc.Root.Hosts.Add(second);
            var gone = Guid.NewGuid();
            var group = new ConnectionGroup { Name = "Old", HostIds = [gone, second.Id] };
            var vm = new GroupEditViewModel(doc, group, isNew: false, [srv01.Id]);

            Assert.Equal("2 connections selected", vm.CountText);
            vm.Query = "acme";
            Assert.Equal(["srv01"], vm.VisibleChoices.Select(c => c.Name));
            Assert.Equal("Acme", vm.VisibleChoices[0].Path);
            vm.Name = " ";
            Assert.False(vm.Apply());
            Assert.NotNull(vm.ErrorText);
            Assert.Equal("Old", group.Name);
            vm.Name = " New ";
            Assert.Null(vm.ErrorText);
            Assert.True(vm.Apply());
            Assert.Equal("New", group.Name);
            Assert.Equal([gone, second.Id, srv01.Id], group.HostIds);
        });
    }

    private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Build(Window window)
    {
        window.ApplyTemplate();
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(1280, 800));
        root.Arrange(new Rect(0, 0, 1280, 800));
    }
}
