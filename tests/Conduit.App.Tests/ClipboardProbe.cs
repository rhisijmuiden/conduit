using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using Conduit.App.Services;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Resolution;
using RoyalApps.Community.Rdp.WinForms;
using RoyalApps.Community.Rdp.WinForms.Configuration;

namespace Conduit.App.Tests;

public class ClipboardProbe
{
    private static readonly StringBuilder Log = new();
    private static void Say(string s) { lock (Log) { Log.AppendLine($"{DateTime.Now:HH:mm:ss.f} {s}"); File.WriteAllText(Environment.GetEnvironmentVariable("PROBE_LOG")!, Log.ToString()); } }

    [StructLayout(LayoutKind.Explicit, Size = 40)] private struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public ushort vk; [FieldOffset(10)] public ushort scan; [FieldOffset(12)] public uint flags; }
    [DllImport("user32")] private static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    private delegate bool EnumProc(nint h, nint l);
    [DllImport("user32")] private static extern bool EnumWindows(EnumProc p, nint l);
    [DllImport("user32")] private static extern bool EnumChildWindows(nint h, EnumProc p, nint l);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint h, StringBuilder b, int n);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint h, StringBuilder b, int n);

    private static void Keys(params (ushort Vk, ushort Scan, bool Ext)[] chord)
    {
        var list = new List<INPUT>();
        foreach (var k in chord) list.Add(new INPUT { type = 1, vk = k.Vk, scan = k.Scan, flags = k.Ext ? 1u : 0 });
        foreach (var k in chord.Reverse()) list.Add(new INPUT { type = 1, vk = k.Vk, scan = k.Scan, flags = 2u | (k.Ext ? 1u : 0) });
        var n = SendInput((uint)list.Count, [.. list], Marshal.SizeOf<INPUT>());
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        Say($"SendInput {n}/{list.Count} size {Marshal.SizeOf<INPUT>()}, foreground is ours: {pid == Environment.ProcessId}");
    }
    private static readonly (ushort, ushort, bool) Ctrl = (0x11, 29, false), Shift = (0x10, 42, false), V = (0x56, 47, false), C = (0x43, 46, false), Ins = (0x2D, 82, true);

    private static void Windows()
    {
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != Environment.ProcessId || !IsWindowVisible(h)) return true;
            var t = new StringBuilder(300); var c = new StringBuilder(300);
            GetWindowText(h, t, 300); GetClassName(h, c, 300);
            Say($"WINDOW [{c}] '{t}'");
            if (c.ToString() == "#32770") EnumChildWindows(h, (k, _) => { var x = new StringBuilder(500); GetWindowText(k, x, 500); if (x.Length > 0) Say($"   child '{x}'"); return true; }, 0);
            return true;
        }, 0);
    }
    private static string Clip() => WpfApp.Run(() => { try { return Clipboard.GetText(); } catch (Exception e) { return "ERR " + e.Message; } });
    private static void SetClip(string s) => WpfApp.Run(() => Clipboard.SetText(s));
    private static (Window, nint) Show(UIElement e) { var w = new Window { Width = 1100, Height = 820, Content = e, Topmost = true }; w.Show(); w.Activate(); var h = new System.Windows.Interop.WindowInteropHelper(w).Handle; SetForegroundWindow(h); return (w, h); }

    [Fact]
    public async Task Rdp()
    {
        if (Environment.GetEnvironmentVariable("PROBE_SERVER") is not { } exe) return;
        var ct = TestContext.Current.CancellationToken;
        foreach (var file in new[] { @"C:\Windows\System32\mstscax.dll" }) Say($"{file} {FileVersionInfo.GetVersionInfo(file).FileVersion} on {Environment.OSVersion}");
        using var server = Process.Start(new ProcessStartInfo(exe, "33890") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        server.OutputDataReceived += (_, e) => { if (e.Data is { } d) Say("  server: " + d); };
        server.ErrorDataReceived += (_, e) => { if (e.Data is { } d) Say("  server!: " + d); };
        server.BeginOutputReadLine(); server.BeginErrorReadLine();
        await Task.Delay(1500, ct);

        var cred = new Credential { Username = "test", Password = "test" };
        var host = new HostEntry { Name = "lab", Address = "127.0.0.1", Port = 33890, Protocol = Protocol.Rdp };
        var req = new SessionConnectRequest(new ResolvedConnection(host, host.Address, 33890, new ResolvedCredential(cred, false, "", null),
            new ResolvedGateway(false, null, 443, null, false, null)), cred, null);
        RdpSessionView view = null!; Window window = null!; RdpControl rdp = null!;
        try
        {
            SetClip("local-before-connect");
            WpfApp.Run(() =>
            {
                WpfApp.Use(ThemeService.Dark, "en");
                view = new RdpSessionView(req);
                (window, _) = Show(view);
                rdp = (RdpControl)typeof(RdpSessionView).GetField("_rdp", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(view)!;
                var cfg = RdpSessionView.BuildConfiguration(req);
                cfg.Security.AuthenticationLevel = RoyalApps.Community.Rdp.WinForms.Configuration.Connection.AuthenticationLevel.NoAuthenticationOfServer;   // self-signed test server
                rdp.RdpConfiguration = cfg;
                rdp.Connect();
            });
            await Task.Delay(8000, ct);
            Windows();
            Say($"state {WpfApp.Run(() => view.State)} connected {WpfApp.Run(() => rdp.RdpClient?.ConnectionState)} RedirectClipboard {WpfApp.Run(() => rdp.RdpClient?.RedirectClipboard)}");

            Say("--- local -> remote"); SetClip("local-A"); await Task.Delay(3000, ct);
            Say("--- remote -> local"); server.StandardInput.WriteLine("copy remote-B"); await Task.Delay(3000, ct);
            Say($"local clipboard now '{Clip()}' (want remote-B)");
            Say("--- keys"); WpfApp.Run(() => { window.Activate(); rdp.FocusRdpClient(); }); await Task.Delay(500, ct);
            Keys(Ctrl, V); await Task.Delay(1000, ct); Keys(Ctrl, C); await Task.Delay(1000, ct);
            Say("--- hidden tab"); WpfApp.Run(() => view.Visibility = Visibility.Collapsed); await Task.Delay(500, ct);
            SetClip("local-while-hidden"); await Task.Delay(2500, ct);
            WpfApp.Run(() => view.Visibility = Visibility.Visible); await Task.Delay(2500, ct);
            Say("--- files"); var f = Path.Combine(Path.GetTempPath(), "conduit-probe.txt"); File.WriteAllText(f, "hello");
            WpfApp.Run(() => Clipboard.SetFileDropList([f])); await Task.Delay(3000, ct);
            Windows();
        }
        finally
        {
            WpfApp.Run(() => { view?.Dispose(); window?.Close(); });
            try { server.Kill(); } catch { }
        }
    }

    [Fact]
    public async Task Terminal()
    {
        if (Environment.GetEnvironmentVariable("PROBE_SERVER") is null) return;
        var ct = TestContext.Current.CancellationToken;
        TerminalWebView t = null!; Window w = null!;
        var got = new List<string>();
        var init = WpfApp.Run(() => { t = new TerminalWebView("Consolas", 14); t.Input += s => got.Add(s); (w, _) = Show(t.Element); return t.InitializeAsync(); });
        await init;
        WpfApp.Run(() => { w.Activate(); t.Focus(); }); await Task.Delay(1500, ct);
        async Task Press(string name, params (ushort, ushort, bool)[] keys)
        {
            WpfApp.Run(got.Clear); Keys(keys); await Task.Delay(1500, ct);
            Say($"TERMINAL {name}: {System.Text.Json.JsonSerializer.Serialize(WpfApp.Run(() => got.ToArray()))} clipboard '{Clip()}'");
        }
        SetClip("from-windows");
        await Press("Ctrl+V", Ctrl, V); await Press("Ctrl+Shift+V", Ctrl, Shift, V); await Press("Shift+Insert", Shift, Ins); await Press("Ctrl+C no selection", Ctrl, C);
        var web = (Microsoft.Web.WebView2.Wpf.WebView2)t.Element;
        WpfApp.Run(() => t.WriteText("RemoteWord rest\r\n")); await Task.Delay(500, ct);
        await await WpfApp.Run(() => web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", """{"type":"mousePressed","x":40,"y":16,"button":"left","buttons":1,"clickCount":1}""").ContinueWith(_ => Task.CompletedTask));
        foreach (var (type, n) in new[] { ("mouseReleased", 1), ("mousePressed", 2), ("mouseReleased", 2) })
            await WpfApp.Run(() => web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $$"""{"type":"{{type}}","x":40,"y":16,"button":"left","buttons":1,"clickCount":{{n}}}"""));
        await Task.Delay(300, ct);
        await Press("Ctrl+C with selection (want clipboard RemoteWord, no input)", Ctrl, C);
        WpfApp.Run(() => { t.Dispose(); w.Close(); });
    }
}
