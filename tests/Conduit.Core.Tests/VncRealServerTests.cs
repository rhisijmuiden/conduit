using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Conduit.Core.Vnc;

namespace Conduit.Core.Tests;

/// <summary>Against a real TigerVNC server; skipped where Xtigervnc is not installed (Windows, CI).</summary>
public sealed class VncRealServerTests : IDisposable
{
    private const string Password = "pa55word";
    private const string DesktopName = "conduit-test";
    private static int s_display = 700 + Environment.ProcessId % 90;

    private readonly string _directory = Directory.CreateTempSubdirectory("conduit-vnc-").FullName;
    private Process? _server;
    private int _port;

    public void Dispose()
    {
        if (_server is not null)
        {
            // Asked nicely first: only then it removes its lock file and socket in /tmp.
            using (var terminate = Process.Start("/usr/bin/kill", $"{_server.Id}"))
            {
                terminate.WaitForExit();
            }
            if (!_server.WaitForExit(5000))
            {
                _server.Kill();
            }
            _server.Dispose();
        }
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(null, VncProtection.EncryptedUnverified, new[] { "no-identity", "password" })]
    [InlineData("VncAuth", VncProtection.None, new[] { "no-identity", "password" })]
    [InlineData("TLSVnc", VncProtection.EncryptedUnverified, new[] { "no-identity", "password" })]
    [InlineData("TLSNone", VncProtection.EncryptedUnverified, new[] { "no-identity" })]
    [InlineData("X509Vnc", VncProtection.EncryptedVerified, new[] { "verify", "password" })]
    [InlineData("X509None", VncProtection.EncryptedVerified, new[] { "verify" })]
    [InlineData("None", VncProtection.None, new[] { "no-identity" })]
    public async Task Signs_in_and_reads_the_desktop(string? securityTypes, VncProtection protection, string[] calls)
    {
        await StartServerAsync(securityTypes);
        var callbacks = new VncTestCallbacks { Credentials = new(null, Password) };

        await using var connection = await OpenAsync(callbacks);

        Assert.Equal(protection, connection.Protection);
        Assert.Null(connection.PageSecurityType);
        Assert.Equal(calls, callbacks.Calls);
        if (protection == VncProtection.EncryptedVerified)
        {
            using var certificate = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(_directory, "cert.pem"));
            Assert.Equal(Convert.ToBase64String(certificate.GetCertHash(HashAlgorithmName.SHA256)).TrimEnd('='), callbacks.Identity!.Fingerprint);
        }

        await connection.PlayPageAsync();
        var init = await connection.ReadPageAsync(24);
        var name = await connection.ReadPageAsync(BinaryPrimitives.ReadInt32BigEndian(init.AsSpan(20)));
        Assert.Equal(DesktopName, Encoding.UTF8.GetString(name));

        // A full raw screen, asked for while a read is already waiting: both directions at once, many TLS records.
        await connection.WritePageAsync([2, 0, 0, 1, .. VncTest.U32(0)]); // SetEncodings: raw only
        var screen = ReadScreenAsync(connection, init[4] / 8);
        await Task.Delay(50, VncTest.Ct);
        Assert.False(screen.IsCompleted);
        await connection.WritePageAsync([3, 0, 0, 0, 0, 0, .. init.AsSpan(0, 4)]); // FramebufferUpdateRequest
        Assert.Equal(640 * 480, await screen);

        // Closing ends a read that is blocked inside the TLS layer.
        var blocked = connection.ReadAsync(new byte[1], VncTest.Ct).AsTask();
        await connection.DisposeAsync();
        await Task.WhenAny(blocked).WaitAsync(VncTest.Timeout, VncTest.Ct);
        _ = blocked.Exception;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("VncAuth")]
    [InlineData("X509Vnc")]
    public async Task Wrong_password_is_reported(string? securityTypes)
    {
        await StartServerAsync(securityTypes);

        var ex = await Assert.ThrowsAsync<VncException>(() => OpenAsync(new VncTestCallbacks { Credentials = new(null, "wrong") }));

        Assert.Equal(VncError.AuthFailed, ex.Error);
        Assert.NotNull(ex.ServerReason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Username_sign_in_without_proof_of_identity_asks_first(bool accept)
    {
        await StartServerAsync("TLSPlain");
        var callbacks = new VncTestCallbacks { Credentials = new("nobody", "wrong"), AcceptExposedLogin = accept };

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => OpenAsync(callbacks));

        Assert.Equal(accept ? ["no-identity", "exposed", "login"] : ["no-identity", "exposed"], callbacks.Calls);
        Assert.True(accept ? ex is VncException { Error: VncError.AuthFailed } : ex is OperationCanceledException, ex.ToString());
    }

    [Fact]
    public async Task Too_many_attempts_are_refused_with_a_reason()
    {
        await StartServerAsync("VncAuth");
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<VncException>(() => OpenAsync(new VncTestCallbacks()));
        }

        var ex = await Assert.ThrowsAsync<VncException>(() => OpenAsync(new VncTestCallbacks()));

        Assert.Equal(VncError.Refused, ex.Error);
        Assert.Contains("security failures", ex.ServerReason);
    }

    [Fact]
    public async Task Cancelling_ends_a_read_inside_tls()
    {
        await StartServerAsync("TLSNone");
        await using var connection = await OpenAsync(new VncTestCallbacks());
        await connection.PlayPageAsync();
        await connection.ReadPageAsync(24 + DesktopName.Length);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(VncTest.Ct);
        var read = connection.ReadAsync(new byte[1], cts.Token).AsTask();
        await Task.Delay(50, VncTest.Ct);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(VncTest.Timeout, VncTest.Ct));
    }

    /// <summary>Reads one FramebufferUpdate with raw rectangles; returns how many pixels it had.</summary>
    private static async Task<int> ReadScreenAsync(VncConnection connection, int bytesPerPixel)
    {
        var header = await connection.ReadPageAsync(4);
        Assert.Equal(0, header[0]);
        var pixels = 0;
        for (var rectangles = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)); rectangles > 0; rectangles--)
        {
            var rectangle = await connection.ReadPageAsync(12);
            Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(rectangle.AsSpan(8)));
            var size = BinaryPrimitives.ReadUInt16BigEndian(rectangle.AsSpan(4)) * BinaryPrimitives.ReadUInt16BigEndian(rectangle.AsSpan(6));
            await connection.ReadPageAsync(size * bytesPerPixel);
            pixels += size;
        }
        return pixels;
    }

    private async Task<VncConnection> OpenAsync(VncTestCallbacks callbacks)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _port, VncTest.Ct);
        return await VncConnection.OpenAsync(client.GetStream(), "localhost", callbacks, VncTest.Ct).WaitAsync(VncTest.Timeout, VncTest.Ct);
    }

    private async Task StartServerAsync(string? securityTypes)
    {
        Assert.SkipUnless(File.Exists("/usr/bin/Xtigervnc") && File.Exists("/usr/bin/tigervncpasswd"), "Xtigervnc is not installed.");

        var passwordFile = Path.Combine(_directory, "passwd");
        using (var hash = Start("/usr/bin/tigervncpasswd", ["-f"]))
        {
            await hash.StandardInput.WriteLineAsync(Password);
            hash.StandardInput.Close();
            await using var file = File.Create(passwordFile);
            await hash.StandardOutput.BaseStream.CopyToAsync(file, VncTest.Ct);
        }

        // Below the range that the system hands out, which the fake servers of the other tests use.
        var display = Interlocked.Increment(ref s_display);
        _port = 20000 + display;
        List<string> arguments =
        [
            $":{display}", "-rfbport", $"{_port}", "-localhost", "-geometry", "640x480", "-depth", "24",
            "-desktop", DesktopName, "-PasswordFile", passwordFile,
        ];
        if (securityTypes is not null)
        {
            arguments.AddRange(["-SecurityTypes", securityTypes]);
        }
        if (securityTypes?.StartsWith("X509", StringComparison.Ordinal) == true)
        {
            Assert.SkipUnless(File.Exists("/usr/bin/openssl"), "openssl is not installed.");
            var key = Path.Combine(_directory, "key.pem");
            var certificate = Path.Combine(_directory, "cert.pem");
            using var openssl = Start("/usr/bin/openssl",
                ["req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj", "/CN=localhost", "-keyout", key, "-out", certificate]);
            await openssl.WaitForExitAsync(VncTest.Ct);
            arguments.AddRange(["-X509Key", key, "-X509Cert", certificate]);
        }
        _server = Start("/usr/bin/Xtigervnc", arguments);
        var log = new StringBuilder();
        _server.ErrorDataReceived += (_, e) => { lock (log) { log.AppendLine(e.Data); } };
        _server.BeginErrorReadLine();

        for (var deadline = DateTime.UtcNow + VncTest.Timeout; ;)
        {
            try
            {
                // Hanging up at once is a normal, not a failed attempt for the server.
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, _port, VncTest.Ct);
                return;
            }
            catch (SocketException)
            {
                if (_server.HasExited || DateTime.UtcNow > deadline)
                {
                    lock (log)
                    {
                        Assert.Fail($"Xtigervnc did not start: {log}");
                    }
                }
                await Task.Delay(50, VncTest.Ct);
            }
        }
    }

    private static Process Start(string file, IEnumerable<string> arguments) => Process.Start(new ProcessStartInfo(file, arguments)
    {
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    })!;
}
