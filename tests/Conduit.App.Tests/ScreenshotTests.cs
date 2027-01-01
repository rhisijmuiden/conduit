using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views;
using Conduit.App.Views.Dialogs;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;
using Conduit.Core.Updates;
using Microsoft.Web.WebView2.Wpf;
using static Conduit.App.Tests.BehaviourTests;

namespace Conduit.App.Tests;

/// <summary>
/// Makes the screenshots of README.md and README.nl.md: the real windows with made-up connections, in both languages
/// and themes. Only runs when CONDUIT_SCREENSHOTS names an output folder; the release workflow does that after every
/// production release and puts the result on the <c>screenshots</c> branch. Add a scene here and to both READMEs when
/// a feature deserves a picture.
/// </summary>
public class ScreenshotTests
{
    private const string OutputVariable = "CONDUIT_SCREENSHOTS";
    private const string VersionVariable = "CONDUIT_VERSION";
    private const string Password = "a made-up password";
    private const int Width = 1280;
    private const int Height = 800;
    private const double Scale = 2;

    private static readonly string[] Scenes =
        ["sessions", "groups", "credentials", "gateway", "vault", "export", "update-overview", "settings", "updates", "lock"];

    [Theory]
    [InlineData("README.md", "en")]
    [InlineData("README.nl.md", "nl")]
    public void Readme_shows_every_scene(string file, string language)
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Conduit.slnx"))) root = Path.GetDirectoryName(root.TrimEnd('\\', '/'))!;
        var readme = File.ReadAllText(Path.Combine(root, file));
        foreach (var theme in new[] { ThemeService.Dark, ThemeService.Light })
        {
            var shown = Regex.Matches(readme, $@"/conduit/screenshots/{language}/{theme}/([a-z-]+)\.png").Select(m => m.Groups[1].Value);
            Assert.Equal(Scenes.Order(), shown.Distinct().Order());
        }
    }

    [Fact]
    public void Make_screenshots()
    {
        var output = Environment.GetEnvironmentVariable(OutputVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(output), $"{OutputVariable} is not set.");
        WpfApp.Run(() =>
        {
            foreach (var language in new[] { "en", "nl" })
                foreach (var theme in new[] { ThemeService.Dark, ThemeService.Light })
                    Shoot(Directory.CreateDirectory(Path.Combine(output!, language, theme)).FullName, theme, language);
        });
    }

    private static void Shoot(string output, string theme, string language)
    {
        WpfApp.Use(theme, language);
        // Shown on the lock screen, so not a temp path with the name of the computer's user in it.
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Conduit demo"));
        var file = Path.Combine(folder.FullName, "Northwind.cdx");
        try
        {
            var doc = DemoDocument();
            Wait(ConnectionFile.SaveAsync(file, doc, Password.ToCharArray()));

            var settings = TestDocs.TempSettings();
            settings.Current.Theme = theme;
            settings.Current.Language = language;
            var updates = new DemoUpdates();
            var vm = new MainViewModel(settings, new DialogService(), new DemoSessions(), updates);
            vm.Unlock.ShowOpen(file);
            var window = new MainWindow(vm) { Width = Width, Height = Height, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
            TextOptions.SetTextFormattingMode(window, TextFormattingMode.Ideal);   // Display is for 100% scale
            AllowLargerThanScreen(window);
            window.Show();
            Assert.Equal((Width, Height), ((int)window.ActualWidth, (int)window.ActualHeight));

            void Save(string scene, Window? dialog = null)
            {
                Assert.Contains(scene, Scenes);
                if (dialog is not null)
                {
                    dialog.Owner = window;
                    TextOptions.SetTextFormattingMode(dialog, TextFormattingMode.Ideal);
                    dialog.Show();
                }
                Wait(Task.Delay(700));   // layout, animations and the terminal page
                Write(Picture(window, dialog), Path.Combine(output, scene + ".png"));
                dialog?.Close();
            }

            Save("lock");

            using (var pw = Secure(Password)) Wait(vm.Unlock.UnlockAsync(pw));
            Assert.True(vm.IsUnlocked, vm.Unlock.ErrorText);
            doc = vm.CurrentDocument!;
            foreach (var node in vm.RootNodes.Take(2).SelectMany(n => n.SelfAndDescendants()).Where(n => n.IsFolder)) node.IsExpanded = true;

            TreeNodeViewModel Node(string name) => vm.RootNodes.SelectMany(n => n.SelfAndDescendants()).Single(n => n.Name == name);
            foreach (var host in new[] { "dc01", "build01", "web01" }) Wait(vm.ConnectAsync(Node(host)));
            vm.SelectedNode = Node("web01");
            Save("sessions");

            vm.ShowGroupCommand.Execute(vm.Groups[0]);
            foreach (var host in new[] { "shop-app", "shop-db" })
                Wait(vm.OpenGroupHostCommand.ExecuteAsync(vm.OpenGroup!.Hosts.Single(h => h.Node.Name == host)));
            vm.SelectedNode = Node("shop-db");
            Save("groups");

            PropertiesWindow Properties(object model, string section)
            {
                var properties = new PropertiesViewModel(doc, model, TestDocs.FolderNames(doc), isNew: false);
                properties.SelectedSection = properties.Sections.Single(s => s.Key == section);
                return new PropertiesWindow(properties);
            }
            var customer = doc.Root.Folders[0];
            Save("credentials", Properties(customer.Folders[1].Hosts[0], "Credentials"));
            Save("gateway", Properties(customer, "Credentials"));
            Save("export", new ExportWindow(new ExportViewModel(doc, file, new DialogService())));
            Save("update-overview", new UpdateOverviewWindow(new UpdateOverviewViewModel(ColleagueUpdate(doc), "Northwind (shared).cdx")));
            var info = new InfoViewModel(updates, settings);
            Wait(info.CheckCommand.ExecuteAsync(null));
            Save("updates", new InfoWindow(info));

            vm.CurrentPage = ShellPage.Vault;
            Save("vault");
            vm.CurrentPage = ShellPage.Settings;
            Save("settings");

            window.Hide();   // not closed: that runs the close questions
            foreach (var tab in vm.Sessions.ToList()) tab.Dispose();
        }
        finally
        {
            foreach (var mine in folder.GetFiles("Northwind.cdx*")) mine.Delete();
            if (!folder.EnumerateFileSystemInfos().Any()) folder.Delete();
        }
    }

    // ---------------- demo data: names and addresses reserved for documentation ----------------

    private static ConnectionDocument DemoDocument()
    {
        Credential Slot(string name, string user, string? domain = null) => new()
        {
            Name = name, Username = user, Domain = domain, Password = "made up",
            Kind = domain is null ? CredentialKind.Ssh : CredentialKind.Windows,
        };
        var admin = Slot("ADM Northwind", "adm.jansen", "NORTHWIND");
        var gateway = Slot("Gateway Northwind", "gw.jansen", "NORTHWIND");
        var linux = Slot("Linux deploy", "deploy");
        var lab = Slot("Lab", "lab");

        static CredentialRef Use(Credential c) => new() { Mode = CredentialMode.Vault, VaultId = c.Id };
        static HostEntry Host(string name, string address, Protocol protocol) => new() { Name = name, Address = address, Protocol = protocol };

        var doc = new ConnectionDocument { Vault = { admin, gateway, linux, lab } };
        var shopApp = Host("shop-app", "shop-app.northwind.example", Protocol.Ssh);
        var shopDb = Host("shop-db", "shop-db.northwind.example", Protocol.Ssh);
        var shopAdmin = Host("shop-admin", "shop-admin.northwind.example", Protocol.Rdp);
        doc.Root.Folders.Add(new Folder
        {
            Name = "Northwind",
            Credentials = Use(admin),
            Gateway = new GatewaySettings { Mode = GatewayMode.On, Host = "rdgw.northwind.example", Credentials = Use(gateway) },
            Folders =
            {
                new Folder
                {
                    Name = "Windows servers",
                    Hosts =
                    {
                        Host("dc01", "dc01.northwind.example", Protocol.Rdp),
                        Host("files01", "files01.northwind.example", Protocol.Rdp),
                        shopAdmin,
                    },
                },
                new Folder
                {
                    Name = "Linux servers",
                    Credentials = Use(linux),
                    Hosts = { Host("web01", "web01.northwind.example", Protocol.Ssh), shopApp, shopDb },
                },
            },
        });
        doc.Root.Folders.Add(new Folder
        {
            Name = "Lab",
            Credentials = Use(lab),
            Hosts = { Host("build01", "192.0.2.21", Protocol.Vnc), Host("pi-rack", "192.0.2.30", Protocol.Ssh) },
        });
        doc.Root.Folders.Add(new Folder { Name = "Contoso", Hosts = { Host("app01", "app01.contoso.example", Protocol.Rdp) } });
        doc.Groups.Add(new ConnectionGroup { Name = "Webshop", HostIds = [shopApp.Id, shopDb.Id, shopAdmin.Id] });
        return doc;
    }

    private static UpdatePreview ColleagueUpdate(ConnectionDocument doc)
    {
        var master = MasterExport.CreateShareable(doc, new ExportOptions());
        var local = MasterExport.CreateShareable(doc, new ExportOptions());
        foreach (var slot in local.Vault)
        {
            var mine = doc.Vault.Single(c => c.Id == slot.Id);
            (slot.Username, slot.Domain, slot.Password) = (mine.Username, mine.Domain, mine.Password);
        }
        local.MasterDocumentId = master.MasterDocumentId;
        local.MasterNodeIds = [.. master.MasterNodeIds];
        var windows = master.Root.Folders[0].Folders[0];
        windows.Hosts[1].Address = "files02.northwind.example";
        windows.Hosts.Add(new HostEntry { Name = "print01", Address = "print01.northwind.example" });
        return MasterExport.PreviewUpdate(local, master);
    }

    private sealed class DemoUpdates : IUpdateService
    {
        public string CurrentVersion { get; } = Environment.GetEnvironmentVariable(VersionVariable) is { Length: > 0 } v ? v : "0.1.0";

        public UpdateChannel Channel { get; set; }

        public Task<UpdateInfo?> CheckAsync(CancellationToken ct) => Task.FromResult<UpdateInfo?>(null);

        public Task DownloadAndRestartAsync(UpdateInfo info, IProgress<int>? progress, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class DemoSessions : ISessionFactory
    {
        public ISessionView Create(SessionConnectRequest request) => new DemoSession(request);
    }

    /// <summary>A session without a server. SSH shows the app's own terminal with sample output; RDP and VNC only have their tab.</summary>
    private sealed class DemoSession(SessionConnectRequest request) : SessionViewBase(request, "Icon.Terminal")
    {
        private TerminalWebView? _terminal;

        protected override async Task ConnectCoreAsync(SessionConnectRequest request, CancellationToken ct)
        {
            if (Protocol == Protocol.Ssh)
            {
                _terminal = new TerminalWebView("Cascadia Mono, Consolas, monospace", 14);
                SessionContent = _terminal.Element;
                Render();
                await _terminal.InitializeAsync();
                _terminal.WriteText(SampleOutput(request.Connection.Host.Name));
            }
            SetState(SessionState.Connected);
        }

        protected override void DisconnectCore() { }

        protected override void DisposeCore() => _terminal?.Dispose();

        protected override bool IsContentVisible(SessionState state) => _terminal is not null;
    }

    private static string SampleOutput(string host)
    {
        const string green = "\x1b[32m", blue = "\x1b[34m", bold = "\x1b[1m", off = "\x1b[0m";
        var prompt = $"{bold}{green}deploy@{host}{off}:{bold}{blue}~{off}$ ";
        string[] lines = host == "shop-db"
            ?
            [
                prompt + "systemctl status postgresql --no-pager",
                $"{green}●{off} postgresql.service - PostgreSQL RDBMS",
                "     Loaded: loaded (/usr/lib/systemd/system/postgresql.service; enabled)",
                $"     Active: {bold}{green}active (running){off} since Mon 08:02:11 UTC; 3 weeks ago",
                "",
                prompt + "psql shop -c 'select status, count(*) from orders group by 1 order by 1'",
                "  status   | count ",
                "-----------+-------",
                " open      |    42",
                " paid      |   318",
                " shipped   |  1207",
                "(3 rows)",
                "",
                prompt,
            ]
            :
            [
                prompt + "uptime",
                " 09:41:07 up 21 days,  3:12,  1 user,  load average: 0.18, 0.22, 0.20",
                prompt + "df -h / /var",
                "Filesystem      Size  Used Avail Use% Mounted on",
                "/dev/sda2        40G   11G   27G  29% /",
                "/dev/sdb1       200G   84G  106G  45% /var",
                prompt + "docker ps --format 'table {{.Names}}\\t{{.Status}}'",
                "NAMES      STATUS",
                "proxy      Up 3 weeks",
                "frontend   Up 2 days (healthy)",
                "api        Up 2 days (healthy)",
                prompt,
            ];
        return string.Join("\r\n", lines);
    }

    // ---------------- pictures ----------------

    /// <summary>
    /// Draws the window (and a dialog in the middle of it) at twice its size. WPF cannot draw the terminal page, which is
    /// a window of its own, so its picture comes from the browser.
    /// </summary>
    private static BitmapSource Picture(Window window, Window? dialog)
    {
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawImage(Render(window, Width, Height), new Rect(0, 0, Width, Height));
            foreach (var web in Descendants(window).OfType<WebView2>().Where(w => w.IsVisible))
                dc.DrawImage(PageOf(web), web.TransformToAncestor(window).TransformBounds(new Rect(web.RenderSize)));
            if (dialog is not null)
            {
                var area = new Rect(Math.Round((Width - dialog.ActualWidth) / 2), Math.Round((Height - dialog.ActualHeight) / 2), dialog.ActualWidth, dialog.ActualHeight);
                var shadow = new SolidColorBrush(Color.FromArgb(9, 0, 0, 0));
                for (var i = 1; i <= 14; i++) dc.DrawRoundedRectangle(shadow, null, Rect.Inflate(area, i * 2, i * 2), i * 2, i * 2);
                dc.DrawImage(Render(dialog, area.Width, area.Height), area);
            }
        }
        return Render(drawing, Width, Height);
    }

    private static BitmapSource Render(Visual visual, double width, double height)
    {
        var bitmap = new RenderTargetBitmap((int)(width * Scale), (int)(height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static BitmapSource PageOf(WebView2 web)
    {
        var clip = new { x = 0, y = 0, width = web.ActualWidth, height = web.ActualHeight, scale = Scale };
        var answer = Wait(web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot",
            JsonSerializer.Serialize(new { format = "png", clip })));
        using var json = JsonDocument.Parse(answer);
        using var png = new MemoryStream(json.RootElement.GetProperty("data").GetBytesFromBase64());
        return BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    private static void Write(BitmapSource picture, string path)
    {
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(new FormatConvertedBitmap(picture, PixelFormats.Bgr24, null, 0)) } };
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    /// <summary>Windows keeps a window within the screen, and the screen of a build server is small.</summary>
    private static void AllowLargerThanScreen(Window window)
    {
        const int getMinMaxInfo = 0x24, maxTrackSize = 32;   // MINMAXINFO.ptMaxTrackSize
        HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle())!.AddHook((IntPtr _, int message, IntPtr _, IntPtr data, ref bool _) =>
        {
            if (message == getMinMaxInfo)
            {
                Marshal.WriteInt32(data, maxTrackSize, 8000);
                Marshal.WriteInt32(data, maxTrackSize + 4, 8000);
            }
            return IntPtr.Zero;
        });
    }

    private static SecureString Secure(string text)
    {
        var s = new SecureString();
        foreach (var c in text) s.AppendChar(c);
        return s;
    }
}
