using System.Windows;
using System.Windows.Controls;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views;
using Conduit.App.Views.Dialogs;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Sharing;

namespace Conduit.App.Tests;

/// <summary>
/// Loads every XAML file the way the app does. A duplicate x:Key, a missing StaticResource or a XAML parse
/// error throws here (the app would crash at start or when the dialog opens). Windows are never shown.
/// </summary>
public class XamlLoadTests
{
    [Fact]
    public void App_resources_load()
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var resources = Application.Current.Resources;
            Assert.Equal(3, resources.MergedDictionaries.Count);
            Assert.IsType<Style>(resources["ProtocolTag"]);
            Assert.NotNull(resources["ProtocolTagConv"]);
        });
    }

    [Fact]
    public void Dark_and_light_theme_define_the_same_keys()
    {
        WpfApp.Run(() =>
        {
            static HashSet<string> Keys(string file) =>
                new ResourceDictionary { Source = new Uri($"pack://application:,,,/Conduit;component/Themes/{file}") }
                    .Keys.Cast<object>().Select(k => k.ToString()!).ToHashSet();

            var dark = Keys("Dark.xaml");
            var light = Keys("Light.xaml");
            Assert.Empty(dark.Except(light));
            Assert.Empty(light.Except(dark));
        });
    }

    [Theory]
    [InlineData(ThemeService.Dark, "en")]
    [InlineData(ThemeService.Light, "nl")]
    public void Main_window_and_pages_build(string theme, string language)
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(theme, language);
            var settings = TestDocs.TempSettings();
            var updates = new FakeUpdates();
            var vm = new MainViewModel(settings, new DialogService(), new NoSessions(), updates);
            Build(new MainWindow(vm));

            var doc = TestDocs.Sample();
            Build(new VaultView { DataContext = new VaultViewModel(doc, new DialogService(), () => { }) });
            Build(new SettingsView { DataContext = new SettingsViewModel(settings, updates, () => { }) });
            Build(new UnlockView { DataContext = new UnlockViewModel(_ => Task.CompletedTask) });
            Build(new SessionStatusOverlay());
        });
    }

    [Theory]
    [InlineData(ThemeService.Dark, "en")]
    [InlineData(ThemeService.Light, "nl")]
    public void Dialogs_build(string theme, string language)
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(theme, language);
            var doc = TestDocs.Sample();
            var names = TestDocs.FolderNames(doc);
            var acme = doc.Root.Folders[0];
            var newHost = new HostEntry { Name = "New host" };
            acme.Hosts.Add(newHost);

            Build(new ChangePasswordWindow());
            Build(new CredentialPromptWindow("Title", "Message", doc.Vault[0], canSaveToVault: true));
            Build(new CredentialPromptWindow("Title", "Message", doc.Vault[0], canSaveToVault: true, askDomain: false));
            Build(new ExportWindow(new ExportViewModel(doc, "acme.cdx", new DialogService())));
            Build(new GroupWindow(new GroupEditViewModel(doc, new ConnectionGroup { Name = "Webshop", HostIds = [newHost.Id] }, isNew: false)));
            Build(new InfoWindow(new InfoViewModel(new FakeUpdates(), TestDocs.TempSettings())));
            Build(new MessageDialog("Title", "Message", "OK", "No", "Cancel", danger: true));
            Build(new PasswordPromptWindow("Title", "Message"));
            Build(new PropertiesWindow(new PropertiesViewModel(doc, newHost, names, isNew: true)));
            Build(new PropertiesWindow(new PropertiesViewModel(doc, acme.Hosts[0], names, isNew: false)));
            Build(new PropertiesWindow(new PropertiesViewModel(doc, acme, names, isNew: false)));
            foreach (var preview in new[] { TestDocs.RiskyUpdate(), new UpdatePreview(new MergeResult(0, 0, 0, 0), []) })
                Build(new UpdateOverviewWindow(new UpdateOverviewViewModel(preview, "acme.cdx")));
            Build(new HostKeyPromptWindow("srv01:22", "ssh-ed25519", "AAAA", stored: null));
            Build(new HostKeyPromptWindow("srv01:22", "rsa-sha2-512", "AAAA", stored: new KnownHost { KeyType = "ssh-ed25519", Fingerprint = "BBBB" }));
            Build(new HostKeyPromptWindow("srv01:22", "ssh-ed25519", "AAAA", stored: new KnownHost { KeyType = "ssh-ed25519", Fingerprint = "BBBB" }));
        });
    }

    /// <summary>Applies templates and lays out the visible content, which resolves the StaticResources in templates.</summary>
    private static void Build(FrameworkElement element)
    {
        element.ApplyTemplate();
        var root = element is Window { Content: FrameworkElement content } ? content : element;
        root.Measure(new Size(1280, 800));
        root.Arrange(new Rect(0, 0, 1280, 800));
        // Not closed: the windows were never shown, and MainWindow.OnClosing runs the app's close flow.
    }
}
