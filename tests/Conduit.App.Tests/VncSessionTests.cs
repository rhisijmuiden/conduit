using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Conduit.App.Services;
using Conduit.App.Views.Sessions;
using Conduit.Core.Model;
using Conduit.Core.Resolution;

namespace Conduit.App.Tests;

/// <summary>
/// The whole chain in a real window: <see cref="VncSessionView"/>, WebView2, noVNC and a small VNC server on loopback.
/// Needs the WebView2 runtime (part of Windows 11 and of the GitHub runners).
/// </summary>
public class VncSessionTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connects_draws_sends_keys_ends_and_reconnects(bool withPassword)
    {
        using var server = new MiniVncServer(withPassword);
        var host = new HostEntry { Name = "lab", Address = "127.0.0.1", Port = server.Port, Protocol = Protocol.Vnc };
        var credential = withPassword ? new Credential { Password = "secret" } : null;
        var request = new SessionConnectRequest(
            new ResolvedConnection(host, host.Address, server.Port, new ResolvedCredential(credential, false, "", null),
                new ResolvedGateway(false, null, 443, null, false, null)), credential, null);

        var (window, view) = WpfApp.Run(() =>
        {
            WpfApp.Use(ThemeService.Dark, "en");
            var v = new VncSessionView(request, new NoKeys());
            var w = new Window { Width = 900, Height = 600, Content = v, ShowActivated = false, ShowInTaskbar = false };
            w.Show();
            return (w, v);
        });
        try
        {
            for (var round = 0; round < 2; round++)   // the second time is a reconnect of the same tab
            {
                var client = server.AcceptAsync();
                await WpfApp.Run(() => view.ConnectAsync(request)).WaitAsync(Limit, TestContext.Current.CancellationToken);
                Assert.Equal((SessionState.Connected, null), WpfApp.Run(() => (view.State, view.LastError)));

                using var session = await client.WaitAsync(Limit, TestContext.Current.CancellationToken);
                await session.FrameHandled.WaitAsync(Limit, TestContext.Current.CancellationToken);   // noVNC asks for the next frame after drawing the first

                WpfApp.Run(() =>
                {
                    var button = Descendants(view).OfType<Button>().Single(b => b.Name == "CtrlAltDelButton");
                    Assert.True(button.IsEnabled);
                    button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                });
                await session.CtrlAltDel.WaitAsync(Limit, TestContext.Current.CancellationToken);

                // A server that logs off ends the session; a connection that breaks is an error. Disposing right away
                // gives either of the two, depending on whether something of the page was still unread (TCP reset).
                if (round == 0) session.Finish();
                else session.Break();
                await UntilEndedAsync(view);
                Assert.Equal(round == 0 ? SessionState.Disconnected : SessionState.Failed, WpfApp.Run(() => view.State));
            }
        }
        finally
        {
            WpfApp.Run(() =>
            {
                view.Dispose();
                window.Close();
            });
        }
    }

    private static async Task UntilEndedAsync(VncSessionView view)
    {
        var end = DateTime.UtcNow + Limit;
        while (WpfApp.Run(() => view.State) == SessionState.Connected)
        {
            Assert.True(DateTime.UtcNow < end, "The session is still shown as connected.");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var below in Descendants(child)) yield return below;
        }
    }

    private sealed class NoKeys : IHostKeyStore
    {
        public HostKeyStatus Check(string host, int port, string keyType, string fingerprint, out string? storedFingerprint)
        {
            storedFingerprint = null;
            return HostKeyStatus.Unknown;
        }

        public void Trust(string host, int port, string keyType, string fingerprint)
        {
        }
    }

    /// <summary>RFB 3.8 with a 64x48 screen. Accepts any VNC password response: the DES part is tested in Conduit.Core.Tests.</summary>
    private sealed class MiniVncServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly bool _withPassword;

        public MiniVncServer(bool withPassword)
        {
            _withPassword = withPassword;
            _listener.Start();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public async Task<Session> AcceptAsync()
        {
            var client = await _listener.AcceptTcpClientAsync();
            var s = client.GetStream();
            await s.WriteAsync("RFB 003.008\n"u8.ToArray());
            await ReadAsync(s, 12);
            await s.WriteAsync(new byte[] { 1, (byte)(_withPassword ? 2 : 1) });
            await ReadAsync(s, 1);
            if (_withPassword)
            {
                await s.WriteAsync(new byte[16]);
                await ReadAsync(s, 16);
            }
            await s.WriteAsync(new byte[4]);   // SecurityResult OK
            await ReadAsync(s, 1);             // ClientInit
            byte[] init = [0, 64, 0, 48, 32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0, 0, 0, 0, 3, .. "lab"u8];
            await s.WriteAsync(init);
            return new Session(client);
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed class Session : IDisposable
    {
        private readonly TcpClient _client;
        private readonly TaskCompletionSource _frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _keys = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Session(TcpClient client)
        {
            _client = client;
            _ = Task.Run(ServeAsync);
        }

        public Task FrameHandled => _frame.Task;

        public Task CtrlAltDel => _keys.Task;

        public void Finish() => _client.Client.Shutdown(SocketShutdown.Send);

        public void Break()
        {
            _client.LingerState = new LingerOption(true, 0);   // close = reset
            _client.Client.Dispose();   // TcpClient.Dispose would say goodbye first
        }

        public void Dispose() => _client.Dispose();

        private async Task ServeAsync()
        {
            try
            {
                var s = _client.GetStream();
                var requests = 0;
                var down = new HashSet<uint>();
                while (true)
                {
                    switch ((await ReadAsync(s, 1))[0])
                    {
                        case 0: await ReadAsync(s, 19); break;                       // SetPixelFormat
                        case 2:                                                      // SetEncodings
                            await ReadAsync(s, BinaryPrimitives.ReadUInt16BigEndian((await ReadAsync(s, 3)).AsSpan(1)) * 4);
                            break;
                        case 3:                                                      // FramebufferUpdateRequest
                            await ReadAsync(s, 9);
                            if (++requests == 1) await s.WriteAsync((byte[])[0, 0, 0, 1, 0, 0, 0, 0, 0, 64, 0, 48, 0, 0, 0, 0, .. new byte[64 * 48 * 4]]);
                            else _frame.TrySetResult();
                            break;
                        case 4:                                                      // KeyEvent
                            var key = await ReadAsync(s, 7);
                            if (key[0] == 1) down.Add(BinaryPrimitives.ReadUInt32BigEndian(key.AsSpan(3)));
                            if (down.IsSupersetOf([0xFFE3u, 0xFFE9u, 0xFFFFu])) _keys.TrySetResult();
                            break;
                        case 5: await ReadAsync(s, 5); break;                        // PointerEvent
                        case 6:                                                      // ClientCutText (negative = extended)
                            await ReadAsync(s, Math.Abs(BinaryPrimitives.ReadInt32BigEndian((await ReadAsync(s, 7)).AsSpan(3))));
                            break;
                        case var type: throw new InvalidDataException($"Unexpected message {type}.");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidDataException or InvalidOperationException)
            {
                _frame.TrySetException(ex);
                _keys.TrySetException(ex);
                _ = _frame.Task.Exception;
                _ = _keys.Task.Exception;
            }
        }
    }

    private static async Task<byte[]> ReadAsync(Stream s, int count)
    {
        var bytes = new byte[count];
        await s.ReadExactlyAsync(bytes);
        return bytes;
    }
}
