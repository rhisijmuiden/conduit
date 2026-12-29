using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.App.Views.Dialogs;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Resolution;
using Conduit.Core.Vnc;

namespace Conduit.App.Tests;

/// <summary>VNC session: embedded page, messages, strip, dialogs and options. The page itself is tested by tests/vnc-page.</summary>
public partial class VncTests
{
    // ---------------- embedded page ----------------

    [Fact]
    public void Every_module_import_resolves_to_an_embedded_file()
    {
        var todo = new Queue<string>(["/vnc.js"]);
        var seen = new HashSet<string>(todo);
        while (todo.TryDequeue(out var path))
        {
            var name = EmbeddedAssets.Resolve("vnc/", path);
            Assert.True(name is not null, $"{path} is not embedded");
            using var reader = new StreamReader(EmbeddedAssets.Open(name));
            foreach (Match import in Import().Matches(reader.ReadToEnd()))
            {
                var target = new Uri(new Uri(VncWebView.Origin + path), import.Groups[1].Value).AbsolutePath;
                if (seen.Add(target)) todo.Enqueue(target);
            }
        }
        Assert.Contains("/novnc/core/rfb.js", seen);
        Assert.Contains("/novnc/vendor/pako/lib/zlib/inflate.js", seen);
    }

    [GeneratedRegex("""^\s*(?:(?:import|export)\s[^;'"()=]*?\bfrom\s*|import\s*)['"]([^'"]+)['"]""", RegexOptions.Multiline)]
    private static partial Regex Import();

    [Theory]
    [InlineData("terminal/", "/terminal.html")]
    [InlineData("terminal/", "/xterm.js")]
    [InlineData("vnc/", "/vnc.html")]
    [InlineData("vnc/", "/vnc.css")]
    [InlineData("vnc/", "/novnc/core/util/cursor.js")]
    public void Page_files_are_served(string prefix, string path)
    {
        var name = EmbeddedAssets.Resolve(prefix, path);
        Assert.NotNull(name);
        using var stream = EmbeddedAssets.Open(name);
        Assert.True(stream.Length > 0);
        Assert.NotEqual("application/octet-stream", EmbeddedAssets.ContentType(name));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("")]
    [InlineData("vnc.html")]
    [InlineData("/missing.js")]
    [InlineData("/../terminal/terminal.html")]
    [InlineData("/novnc/../vnc.html")]
    [InlineData("/novnc//core/rfb.js")]
    [InlineData("/novnc\\core\\rfb.js")]
    [InlineData("/%2e%2e/terminal/terminal.html")]
    [InlineData("/..%2fterminal%2fterminal.html")]
    [InlineData("/./vnc.html")]
    [InlineData("/VNC.HTML")]
    [InlineData("/novnc/LICENSE.txt")]
    public void Anything_else_is_refused(string path) => Assert.Null(EmbeddedAssets.Resolve("vnc/", path));

    // ---------------- messages ----------------

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(70_000)]
    public void Bytes_message_is_json_with_base64(int length)
    {
        var data = new byte[length];
        new Random(length).NextBytes(data);
        using var doc = JsonDocument.Parse(VncWebView.RxMessage(data));
        Assert.Equal("rx", doc.RootElement.GetProperty("t").GetString());
        Assert.Equal(data, doc.RootElement.GetProperty("d").GetBytesFromBase64());
        Assert.Equal(2, doc.RootElement.EnumerateObject().Count());
        Assert.StartsWith("{\"t\":\"out\",\"d\":\"", EmbeddedAssets.BytesMessage("out", data));
    }

    [Fact]
    public void Server_reason_is_plain_and_short()
    {
        Assert.Equal("Too many attempts", VncWebView.CleanReason("Too many\u001b\r\n attempts\0"));
        Assert.Equal(300, VncWebView.CleanReason(new string('x', 5000))!.Length);
        Assert.Null(VncWebView.CleanReason("\r\n "));
        Assert.Null(VncWebView.CleanReason(null));
    }

    [Fact]
    public void Key_fingerprint_is_unpadded_sha256() =>
        Assert.Equal("ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0", VncWebView.KeyFingerprint(Encoding.ASCII.GetBytes("abc")));

    // ---------------- credentials and identities ----------------

    [Fact]
    public void Stored_credential_is_used_only_when_it_answers_the_question()
    {
        var passwordOnly = new Credential { Password = "pw" };
        var full = new Credential { Username = "adm", Domain = "ACME", Password = "pw" };
        Assert.Same(passwordOnly, VncSessionView.Usable(passwordOnly, needsUsername: false));
        Assert.Null(VncSessionView.Usable(passwordOnly, needsUsername: true));
        Assert.Same(full, VncSessionView.Usable(full, needsUsername: true));
        Assert.Null(VncSessionView.Usable(new Credential { Username = "adm" }, needsUsername: false));
        Assert.Null(VncSessionView.Usable(null, needsUsername: false));

        // An account is not given to a server that only asks for a VNC password.
        Assert.False(VncSessionView.MayAnswer(full, needsUsername: false));
        Assert.True(VncSessionView.MayAnswer(full, needsUsername: true));
        Assert.True(VncSessionView.MayAnswer(passwordOnly, needsUsername: false));
        Assert.Equal("ACME\\adm", VncSessionView.AccountName(full));
        Assert.Equal("adm", VncSessionView.AccountName(new Credential { Username = "adm" }));
    }

    [Theory]
    [InlineData(6, true, false)]    // RA2ne: the server key was checked
    [InlineData(16, false, false)]
    [InlineData(16, true, true)]
    [InlineData(30, true, true)]
    [InlineData(113, true, true)]
    public void Account_is_not_handed_to_an_unproven_server_without_asking(int type, bool needsUsername, bool exposed) =>
        Assert.Equal(exposed, VncSessionView.ExposesLogin(type, needsUsername));

    [Fact]
    public void Known_identity_is_found_for_the_same_host_and_port_only()
    {
        var doc = new ConnectionDocument();
        var store = new DocumentHostKeyStore(() => doc, () => { });
        Assert.False(VncSessionView.HasKnownIdentity(store, "srv01", 5900));
        doc.TrustHostKey("srv01", 5900, VncServerIdentity.Rsa, "BBBB");
        Assert.True(VncSessionView.HasKnownIdentity(store, "srv01", 5900));
        Assert.False(VncSessionView.HasKnownIdentity(store, "srv01", 5901));
        doc.TrustHostKey("srv01", 5900, VncServerIdentity.X509, "CCCC");
        Assert.True(VncSessionView.HasKnownIdentity(store, "srv01", 5900));
        Assert.True(VncSessionView.HasKnownIdentity(new DocumentHostKeyStore(() => null, () => { }), "srv01", 5901));   // locked
    }

    [Fact]
    public async Task Timeout_stands_still_while_paused()
    {
        var timeout = new VncSessionView.PausableTimeout(TimeSpan.FromMilliseconds(300));
        using (timeout.Pause())
        {
            await Task.Delay(700, TestContext.Current.CancellationToken);
            Assert.False(timeout.Token.IsCancellationRequested);
        }
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        Assert.True(timeout.Token.IsCancellationRequested);

        var stopped = new VncSessionView.PausableTimeout(TimeSpan.FromMilliseconds(300));
        stopped.Stop();
        stopped.Restart();
        await Task.Delay(700, TestContext.Current.CancellationToken);
        Assert.False(stopped.Token.IsCancellationRequested);
    }

    // ---------------- clipboard ----------------

    [Fact]
    public void Clipboard_sends_new_text_once()
    {
        WpfApp.Run(() =>
        {
            var clipboard = new VncClipboard();
            var data = new DataObject(DataFormats.UnicodeText, "a\r\nb");
            Assert.Equal("a\nb", clipboard.TakeFrom(data));
            Assert.Equal("a\nb", clipboard.TakeFrom(data));   // pasting twice sends it twice
            Assert.Null(clipboard.TakeFrom(new DataObject(DataFormats.UnicodeText, new string('x', VncWebView.MaxClipboard + 1))));
            Assert.Equal("c", clipboard.TakeFrom(new DataObject(DataFormats.UnicodeText, "c")));
        });
    }

    [Fact]
    public void Clipboard_keeps_text_of_password_managers_here()
    {
        WpfApp.Run(() =>
        {
            static DataObject Text(string format, object value)
            {
                var data = new DataObject(DataFormats.UnicodeText, "secret");
                data.SetData(format, value);
                return data;
            }

            Assert.Null(new VncClipboard().TakeFrom(Text("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream([1]))));
            Assert.Null(new VncClipboard().TakeFrom(Text("CanIncludeInClipboardHistory", new MemoryStream([0, 0, 0, 0]))));
            Assert.Null(new VncClipboard().TakeFrom(Text("CanUploadToCloudClipboard", new MemoryStream([0, 0, 0, 0]))));
            Assert.Null(new VncClipboard().TakeFrom(Text("Clipboard Viewer Ignore", new MemoryStream([1]))));
            Assert.Equal("secret", new VncClipboard().TakeFrom(Text("CanIncludeInClipboardHistory", new MemoryStream([1, 0, 0, 0]))));
        });
    }

    // ---------------- UI ----------------

    [Theory]
    [InlineData(ThemeService.Dark, "en")]
    [InlineData(ThemeService.Light, "nl")]
    public void Strip_and_dialogs_build(string theme, string language)
    {
        WpfApp.Run(() =>
        {
            WpfApp.Use(theme, language);
            var strip = new VncSessionStrip();
            Build(strip);
            var pill = (Label)strip.FindName("Pill");
            foreach (var (protection, signInOnly, key) in new[]
                     {
                         (VncProtection.None, false, "Vnc_NotEncrypted"),
                         (VncProtection.None, true, "Vnc_NotEncrypted"),
                         (VncProtection.EncryptedUnverified, false, "Vnc_Unverified"),
                         (VncProtection.EncryptedVerified, false, "Vnc_Encrypted"),
                     })
            {
                strip.SetProtection(protection, signInOnly);
                Build(strip);
                Assert.Equal(Loc.Get(key), pill.Content);
                Assert.NotNull(pill.Tag);
            }
            Build(new CredentialPromptWindow("Title", "Message", null, canSaveToVault: false, passwordOnly: true));
            Build(new HostKeyPromptWindow("srv01:5900", VncServerIdentity.X509, "AAAA", stored: null));
            WpfApp.Use(ThemeService.Dark, "en");
        });
    }

    [Fact]
    public void Ctrl_alt_del_needs_a_session_that_is_not_view_only()
    {
        WpfApp.Run(() =>
        {
            var strip = new VncSessionStrip();
            var button = (Button)strip.FindName("CtrlAltDelButton");
            var changes = 0;
            strip.ViewOnlyChanged += (_, _) => changes++;
            Assert.False(button.IsEnabled);
            strip.Connected = true;
            Assert.True(button.IsEnabled);
            strip.ViewOnly = true;
            Assert.False(button.IsEnabled);
            Assert.Equal(1, changes);
        });
    }

    [Fact]
    public void Session_view_starts_with_the_options_of_the_host_and_can_be_closed_unused()
    {
        WpfApp.Run(() =>
        {
            var doc = new ConnectionDocument();
            var host = new HostEntry { Name = "srv", Address = "srv", Protocol = Protocol.Vnc };
            host.Vnc.ViewOnly = true;
            host.Vnc.ScaleToFit = false;
            doc.Root.Hosts.Add(host);
            var request = new SessionConnectRequest(ConnectionResolver.Resolve(doc, host.Id), null, null);
            var view = Assert.IsType<VncSessionView>(new SessionFactory(new DocumentHostKeyStore(() => doc, () => { })).Create(request));
            var strip = FindAll<VncSessionStrip>(view).Single();
            Assert.True(strip.ViewOnly);
            Assert.False(strip.FitToWindow);
            view.Disconnect();
            view.Dispose();
            view.Dispose();
            Assert.Equal(SessionState.Idle, view.State);
        });
    }

    [Fact]
    public void Properties_round_trip_the_vnc_options()
    {
        WpfApp.Run(() =>
        {
            var doc = new ConnectionDocument();
            var host = new HostEntry { Name = "srv", Address = "srv", Protocol = Protocol.Vnc };
            host.Vnc.ScaleToFit = false;
            doc.Root.Hosts.Add(host);
            var vm = new PropertiesViewModel(doc, host, TestDocs.FolderNames(doc), isNew: false);
            Assert.False(vm.VncScaleToFit);
            Assert.True(vm.VncShareClipboard);
            Assert.False(vm.VncViewOnly);
            Build(new PropertiesWindow(vm));

            vm.VncScaleToFit = true;
            vm.VncShareClipboard = false;
            vm.VncViewOnly = true;
            Assert.False(host.Vnc.ViewOnly);   // nothing is written before OK
            Assert.True(vm.Apply());
            Assert.True(host.Vnc.ScaleToFit);
            Assert.False(host.Vnc.ShareClipboard);
            Assert.True(host.Vnc.ViewOnly);
        });
    }

    private static void Build(FrameworkElement element)
    {
        element.ApplyTemplate();
        var root = element is Window { Content: FrameworkElement content } ? content : element;
        root.Measure(new Size(1280, 800));
        root.Arrange(new Rect(0, 0, 1280, 800));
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
