using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views;
using Conduit.Core.Model;
using Conduit.Core.Storage;
using Conduit.Core.Updates;

namespace Conduit.App.Tests;

/// <summary>Regression tests for issues found in the first Windows test round.</summary>
public class BehaviourTests
{
    [Fact]
    public void Plural_uses_singular_for_one()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            Assert.Equal("1 folder", Loc.Plural("Count_Folder", 1));
            Assert.Equal("2 folders", Loc.Plural("Count_Folder", 2));
            Assert.Equal("1 folder, 1 host", Loc.Format("Status_DocumentSummary", Loc.Plural("Count_Folder", 1), Loc.Plural("Count_Host", 1)));

            Loc.Instance.SetLanguage("nl");
            Assert.Equal("1 map", Loc.Plural("Count_Folder", 1));
            Assert.Equal("0 mappen", Loc.Plural("Count_Folder", 0));
            Loc.Instance.SetLanguage("en");
        });
    }

    [Fact]
    public void Properties_error_clears_when_the_field_is_filled()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var doc = TestDocs.Sample();
            var host = new HostEntry { Name = "New host" };
            doc.Root.Folders[0].Hosts.Add(host);
            var vm = new PropertiesViewModel(doc, host, TestDocs.FolderNames(doc), isNew: true);

            Assert.False(vm.Apply());
            Assert.Equal(Loc.Get("Props_ErrorAddress"), vm.ErrorText);

            vm.Address = "srv02.acme.example";
            Assert.Null(vm.ErrorText);
        });
    }

    [Fact]
    public void Inherit_preview_follows_unsaved_name_and_modes()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var doc = TestDocs.Sample();
            var host = new HostEntry { Name = "New host" };
            doc.Root.Folders[0].Hosts.Add(host);
            var vm = new PropertiesViewModel(doc, host, TestDocs.FolderNames(doc), isNew: true);

            vm.Name = "srv02";
            var row = Assert.Single(vm.InheritRows);
            Assert.Equal("srv02", row.Host);
            Assert.Equal("ADM Acme", row.Credential);
            Assert.Equal(Loc.Format("Props_InheritFromFolder", "Acme"), row.CredentialSource);
            Assert.Equal(Loc.Format("Props_InheritFromFolder", "Acme"), row.GatewaySource);

            vm.CredentialMode = CredentialMode.Ask;
            Assert.Equal(Loc.Get("Props_InheritOnHost"), Assert.Single(vm.InheritRows).CredentialSource);
        });
    }

    [Fact]
    public void Inherit_with_nothing_set_does_not_claim_set_on_host()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var doc = new ConnectionDocument();
            var host = new HostEntry { Name = "New host" };
            doc.Root.Hosts.Add(host);
            var vm = new PropertiesViewModel(doc, host, TestDocs.FolderNames(doc), isNew: true);

            Assert.Equal(Loc.Get("Props_InheritNotSet"), Assert.Single(vm.InheritRows).CredentialSource);
        });
    }

    [Fact]
    public void Title_bar_language_follows_automation_select()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var vm = new MainViewModel(TestDocs.TempSettings(), new DialogService(), new NoSessions(), new FakeUpdates(), FakeServer.Services());
            var window = new MainWindow(vm);   // never shown
            try
            {
                var nl = FindAll<RadioButton>(window).Single(r => r.GroupName == "TitleLang" && Equals(r.Content, "NL"));
                var peer = (ISelectionItemProvider)UIElementAutomationPeer.CreatePeerForElement(nl);
                peer.Select();
                Assert.Equal("nl", Loc.Instance.Language);
            }
            finally
            {
                Loc.Instance.SetLanguage("en");
            }
        });
    }

    [Fact]
    public void Old_update_token_is_dropped_from_the_settings_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"conduit-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{ "Language": "nl", "UpdateTokenProtected": "AQAAANCM" }""");
            var settings = new AppSettingsService(path);
            Assert.Equal("nl", settings.Current.Language);

            settings.Save();
            Assert.DoesNotContain("UpdateToken", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.Forbidden)]
    [InlineData(System.Net.HttpStatusCode.TooManyRequests)]
    [InlineData(System.Net.HttpStatusCode.NotFound)]
    public void Refused_update_check_asks_to_try_again_later(System.Net.HttpStatusCode status)
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var vm = new InfoViewModel(new RefusedUpdates(status), TestDocs.TempSettings());
            vm.CheckCommand.Execute(null);   // the stub fails synchronously
            Assert.Equal(Loc.Get("Info_StatusUnavailable"), vm.StatusText);
        });
    }

    private sealed class RefusedUpdates(System.Net.HttpStatusCode status) : IUpdateService
    {
        public string CurrentVersion => "0.0.0";
        public UpdateChannel Channel { get; set; }
        public Task<UpdateInfo?> CheckAsync(CancellationToken ct) =>
            Task.FromException<UpdateInfo?>(new System.Net.Http.HttpRequestException("refused", null, status));
        public Task DownloadAndRestartAsync(UpdateInfo info, IProgress<int>? progress, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public void Vault_save_button_writes_the_file_and_closes_the_vault()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var dir = Directory.CreateTempSubdirectory("conduit-tests").FullName;
            try
            {
                var path = Path.Combine(dir, "test.cdx");
                var vm = new MainViewModel(TestDocs.TempSettings(), new DialogService(), new NoSessions(), new FakeUpdates(), FakeServer.Services());
                var window = new MainWindow(vm);   // never shown
                vm.Unlock.ShowCreate(path);
                using var password = new SecureString();
                foreach (var c in "correct horse") password.AppendChar(c);
                Wait(vm.Unlock.CreateAsync(password, password));
                Assert.True(vm.IsUnlocked, vm.Unlock.ErrorText);

                vm.CurrentPage = ShellPage.Vault;
                vm.Vault!.AddCommand.Execute(null);
                vm.Vault.Selected!.Name = "ADM Test";
                Assert.True(vm.IsDirty);

                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);   // let bindings settle
                var button = FindAll<Button>(window).Single(b => b.Name == "SaveButton");
                Assert.Same(vm.SaveAndCloseVaultCommand, button.Command);
                Wait(vm.SaveAndCloseVaultCommand.ExecuteAsync(null));

                Assert.False(vm.IsDirty);
                Assert.Equal(ShellPage.Sessions, vm.CurrentPage);
                var saved = Wait(ConnectionFile.LoadAsync(path, "correct horse".ToCharArray()));
                Assert.Equal("ADM Test", Assert.Single(saved.Vault).Name);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        });
    }

    [Fact]
    public void Ssh_credential_has_no_domain_field()
    {
        var model = new Credential { Name = "root" };
        var item = new CredentialItemViewModel(model, 0, () => { });
        Assert.True(item.ShowDomain);
        Assert.False(item.ShowPrivateKey);

        item.Kind = CredentialKind.Ssh;
        Assert.Equal(CredentialKind.Ssh, model.Kind);
        Assert.False(item.ShowDomain);
        Assert.True(item.ShowPrivateKey);

        // What is stored stays visible.
        item.Domain = "ACME";
        Assert.True(item.ShowDomain);

        // Credential from an older file, without a kind: a private key means SSH, also while the key is being replaced.
        var old = new CredentialItemViewModel(new Credential { PrivateKeyPem = "key" }, 0, () => { });
        Assert.Equal(CredentialKind.Ssh, old.Kind);
        old.PrivateKeyPem = null;
        Assert.True(old.ShowPrivateKey);
    }

    /// <summary>Waits for a task on the UI thread while its continuations keep running.</summary>
    internal static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    internal static T Wait<T>(Task<T> task)
    {
        Wait((Task)task);
        return task.Result;
    }

    private static IEnumerable<T> FindAll<T>(DependencyObject parent) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var nested in FindAll<T>(child)) yield return nested;
        }
    }
}
