using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Conduit.Core.Vnc;

namespace Conduit.Core.Tests;

public class VncHandshakeTests
{
    private static readonly byte[] Challenge = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];

    private static async Task<VncException> FailsAsync(VncError error, Func<Stream, Task> script, VncTestCallbacks? callbacks = null)
    {
        await using var server = await VncFakeServer.StartAsync(script);
        var ex = await Assert.ThrowsAsync<VncException>(() => server.OpenAsync(callbacks ?? new()));
        Assert.Equal(error, ex.Error);
        Assert.False(server.Client.CanRead, "The stream must be closed after a failure.");
        await server.Script.WaitAsync(VncTest.Timeout, VncTest.Ct);
        return ex;
    }

    [Theory]
    [InlineData("003.003", "003.003")]
    [InlineData("003.005", "003.003")]
    [InlineData("003.006", "003.003")]
    [InlineData("003.007", "003.007")]
    [InlineData("003.008", "003.008")]
    [InlineData("003.889", "003.008")]
    [InlineData("004.001", "003.008")]
    [InlineData("005.000", "003.008")]
    public async Task Answers_the_version(string offered, string expected)
    {
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await s.SendAsync(Encoding.ASCII.GetBytes($"RFB {offered}\n"));
            await s.ExpectAsync(Encoding.ASCII.GetBytes($"RFB {expected}\n"));
            if (expected == "003.003")
            {
                await s.SendAsync(VncTest.U32(1));
                return;
            }
            await s.SendAsync(1, 1);
            await s.ExpectAsync(1);
            if (expected == "003.008")
            {
                await s.SendAsync(VncTest.U32(0));
            }
        });

        await using var connection = await server.OpenAsync(new VncTestCallbacks());

        Assert.Null(connection.PageSecurityType);
        Assert.Equal(VncProtection.None, connection.Protection);
        await server.Script;
    }

    [Theory]
    [InlineData("SSH-2.0-OpenSSH_9\r\n")]
    [InlineData("HTTP")]
    [InlineData("RFB 003x008\n")]
    [InlineData("RFB 0 3.008\n")]
    [InlineData("RFB 003.0089")]
    [InlineData("RFB 000.000\n")] // UltraVNC repeater
    public async Task Rejects_something_that_is_not_vnc(string greeting) =>
        await FailsAsync(VncError.Protocol, s => s.SendAsync(Encoding.ASCII.GetBytes(greeting)));

    [Fact]
    public async Task Early_close_is_an_io_error()
    {
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await s.SendAsync("RFB 0"u8.ToArray());
            s.Close();
        });

        await Assert.ThrowsAnyAsync<IOException>(() => server.OpenAsync(new VncTestCallbacks()));
        Assert.False(server.Client.CanRead);
    }

    [Theory]
    [InlineData("003.003")]
    [InlineData("003.007")]
    [InlineData("003.008")]
    public async Task Refusal_carries_the_reason(string version)
    {
        var ex = await FailsAsync(VncError.Refused, async s =>
        {
            await s.SendAsync(Encoding.ASCII.GetBytes($"RFB {version}\n"));
            await s.ReceiveAsync(12);
            await s.SendAsync([.. version == "003.003" ? new byte[4] : [0], .. VncTest.Text("Too many\nsecurity\u202e failures\0")]);
        });

        Assert.Equal("Too manysecurity failures", ex.ServerReason);
    }

    [Fact]
    public async Task Huge_reason_is_cut_off()
    {
        var ex = await FailsAsync(VncError.Refused, async s =>
        {
            await s.SendAsync("RFB 003.008\n"u8.ToArray());
            await s.ReceiveAsync(12);
            await s.SendAsync([0, .. VncTest.U32(uint.MaxValue), .. Enumerable.Repeat((byte)'x', 64 * 1024)]);
        });

        Assert.Equal(new string('x', 300), ex.ServerReason);
    }

    [Fact]
    public async Task Reason_that_breaks_off_does_not_hide_the_refusal()
    {
        var ex = await FailsAsync(VncError.Refused, async s =>
        {
            await s.SendAsync("RFB 003.008\n"u8.ToArray());
            await s.ReceiveAsync(12);
            await s.SendAsync([0, .. VncTest.U32(100), .. "Go away"u8]);
            s.Close();
        });

        Assert.Equal("Go away", ex.ServerReason);
    }

    [Theory]
    [InlineData(new byte[] { 2, 16, 30, 6 }, 6)]
    [InlineData(new byte[] { 113, 16, 2, 30 }, 30)]
    [InlineData(new byte[] { 113, 16 }, 16)]
    [InlineData(new byte[] { 200, 113 }, 113)]
    public async Task Leaves_a_type_to_the_page(byte[] offered, int expected)
    {
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await s.OfferAsync(offered, expected);
            await s.SendAsync(42);
            await s.ExpectAsync(7, 8);
        });
        var callbacks = new VncTestCallbacks();

        await using var connection = await server.OpenAsync(callbacks);

        Assert.Equal(expected, connection.PageSecurityType);
        Assert.Equal(expected == 6 ? [] : ["no-identity"], callbacks.Calls);
        await connection.ReadPageAsync(12);
        await connection.WritePageAsync("RFB 003.008\n"u8.ToArray());
        Assert.Equal([1, (byte)expected], await connection.ReadPageAsync(2));
        await connection.WritePageAsync((byte)expected, 7, 8);
        Assert.Equal([42], await connection.ReadPageAsync(1)); // No result of our own in between.
        await server.Script;
    }

    [Fact]
    public async Task Version_33_page_type_is_not_sent_to_the_server()
    {
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await s.SendAsync("RFB 003.003\n"u8.ToArray());
            await s.ReceiveAsync(12);
            await s.SendAsync(VncTest.U32(16));
            await s.ExpectAsync(99);
        });

        await using var connection = await server.OpenAsync(new VncTestCallbacks());

        Assert.Equal(16, connection.PageSecurityType);
        await connection.WritePageAsync([.. "RFB 003.008\n"u8, 16, 99]);
        await server.Script;
    }

    [Fact]
    public async Task Without_a_common_type_nothing_is_chosen()
    {
        var callbacks = new VncTestCallbacks();
        await FailsAsync(VncError.NoSupportedSecurity, async s =>
        {
            await s.SendAsync([.. "RFB 003.008\n"u8, 2, 5, 129]);
            await s.ReceiveAsync(12);
            await s.ExpectClosedAsync();
        }, callbacks);
        Assert.Empty(callbacks.Calls);
    }

    [Theory]
    [InlineData(0u, false)]
    [InlineData(5u, true)]
    [InlineData(uint.MaxValue, true)]
    public async Task Version_33_unknown_type(uint type, bool unsupported) =>
        await FailsAsync(unsupported ? VncError.NoSupportedSecurity : VncError.Refused, async s =>
        {
            await s.SendAsync("RFB 003.003\n"u8.ToArray());
            await s.ReceiveAsync(12);
            await s.SendAsync([.. VncTest.U32(type), .. VncTest.Text("")]);
        });

    [Theory]
    [InlineData("", "491e890de9ace932838a49792f2213f3")]
    [InlineData(null, "491e890de9ace932838a49792f2213f3")]
    [InlineData("password", "b866924125c8eebb9debc1db61c538e2")]
    [InlineData("password-beyond-eight", "b866924125c8eebb9debc1db61c538e2")]
    [InlineData("pässword", "2ce7fa6eb3506fed50904e7e0635a46a")]
    [InlineData("abc", "9c22b4f2088c3465a1562c4b9d6edb04")]
    public void Encrypts_the_challenge(string? password, string expected) => // Expected values made with openssl.
        Assert.Equal(expected, Convert.ToHexStringLower(VncHandshake.EncryptChallenge(Challenge, password)));

    [Theory]
    [InlineData("003.003")]
    [InlineData("003.007")]
    [InlineData("003.008")]
    public async Task VncAuth_signs_in(string version)
    {
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await StartVncAuthAsync(s, version);
            await s.SendAsync(VncTest.U32(0));
        });
        var callbacks = new VncTestCallbacks { Credentials = new(null, "password") };

        await using var connection = await server.OpenAsync(callbacks);

        Assert.Equal(["no-identity", "password"], callbacks.Calls);
        Assert.Null(connection.PageSecurityType);
        await server.Script;
    }

    [Theory]
    [InlineData("003.003", null)]
    [InlineData("003.007", null)]
    [InlineData("003.008", "Authentication failed")]
    public async Task VncAuth_wrong_password(string version, string? reason)
    {
        var ex = await FailsAsync(VncError.AuthFailed, async s =>
        {
            await StartVncAuthAsync(s, version);
            await s.SendAsync([.. VncTest.U32(1), .. reason is null ? [] : VncTest.Text(reason)]);
        }, new() { Credentials = new(null, "password") });

        Assert.Equal(reason, ex.ServerReason);
    }

    private static async Task StartVncAuthAsync(Stream s, string version)
    {
        if (version == "003.003")
        {
            await s.SendAsync("RFB 003.003\n"u8.ToArray());
            await s.ReceiveAsync(12);
            await s.SendAsync(VncTest.U32(2));
        }
        else
        {
            await s.OfferAsync([2], 2, version);
        }
        await s.SendAsync(Challenge);
        await s.ExpectAsync(Convert.FromHexString("b866924125c8eebb9debc1db61c538e2"));
    }

    [Fact]
    public async Task Cancelled_password_prompt_sends_nothing()
    {
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await s.OfferAsync([2], 2);
            await s.SendAsync(Challenge);
            await s.ExpectClosedAsync();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.OpenAsync(new VncTestCallbacks { Credentials = null }));
        await server.Script;
    }

    [Fact]
    public async Task Refused_missing_identity_chooses_nothing()
    {
        var callbacks = new VncTestCallbacks { AcceptNoIdentity = false };
        await FailsAsync(VncError.ServerNotTrusted, async s =>
        {
            await s.SendAsync([.. "RFB 003.008\n"u8, 1, 2]);
            await s.ReceiveAsync(12);
            await s.ExpectClosedAsync();
        }, callbacks);
        Assert.Equal(["no-identity"], callbacks.Calls);
    }

    [Theory]
    [InlineData(new uint[] { 256, 2, 1 }, 1u)]
    [InlineData(new uint[] { 256, 2 }, 2u)]
    [InlineData(new uint[] { 9999, 256 }, 256u)]
    public async Task VeNCrypt_without_tls(uint[] subtypes, uint expected)
    {
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await s.OfferVeNCryptAsync(subtypes, expected);
            if (expected == 2)
            {
                await s.SendAsync(Challenge);
                await s.ReceiveAsync(16);
            }
            if (expected == 256)
            {
                await s.ExpectAsync([.. VncTest.U32(5, 7), .. "admin"u8, .. "gehéim"u8]);
            }
            await s.SendAsync(VncTest.U32(0));
        });
        var callbacks = new VncTestCallbacks { Credentials = new("admin", "gehéim") };

        await using var connection = await server.OpenAsync(callbacks);

        Assert.Equal(expected switch
        {
            1 => ["no-identity"],
            2 => ["no-identity", "password"],
            _ => ["no-identity", "exposed", "login"],
        }, callbacks.Calls);
        Assert.Equal(VncProtection.None, connection.Protection);
        await server.Script;
    }

    [Fact]
    public async Task Exposed_login_can_be_refused()
    {
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await s.OfferAsync([19], 19);
            await s.SendAsync(0, 2);
            await s.ReceiveAsync(2);
            await s.SendAsync([0, 1, .. VncTest.U32(256)]);
            await s.ExpectClosedAsync();
        });
        var callbacks = new VncTestCallbacks { AcceptExposedLogin = false };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.OpenAsync(callbacks));
        Assert.DoesNotContain("login", callbacks.Calls);
        await server.Script;
    }

    [Theory]
    [InlineData(new byte[] { 0, 1 })]
    [InlineData(new byte[] { 0, 2, 255 })]
    [InlineData(new byte[] { 0, 2, 0, 0 })]
    [InlineData(new byte[] { 0, 2, 0, 1, 255, 255, 255, 255 })]
    public async Task VeNCrypt_without_anything_in_common(byte[] script) =>
        await FailsAsync(VncError.NoSupportedSecurity, async s =>
        {
            await s.OfferAsync([19], 19);
            await s.SendAsync(script);
        });

    [Theory]
    [InlineData(258u, new byte[] { 0 })]
    [InlineData(258u, new byte[] { 1, 22, 3, 3, 255, 255, 1, 2, 3 })]
    [InlineData(261u, new byte[] { 0 })]
    [InlineData(261u, new byte[] { 1, 22, 3, 3, 255, 255, 1, 2, 3 })]
    [InlineData(261u, new byte[] { 1 })]
    [InlineData(258u, new byte[] { 1 })]
    public async Task Broken_tls_asks_no_password(uint subtype, byte[] answer)
    {
        var callbacks = new VncTestCallbacks();
        await FailsAsync(VncError.Tls, async s =>
        {
            await s.OfferVeNCryptAsync([subtype], subtype);
            await s.SendAsync(answer);
            s.Close();
        }, callbacks);
        Assert.DoesNotContain("password", callbacks.Calls);
    }

    [Fact]
    public async Task Anonymous_tls_refuses_a_server_with_a_certificate()
    {
        using var certificate = CreateCertificate();
        var callbacks = new VncTestCallbacks();
        await FailsAsync(VncError.Tls, async s =>
        {
            await s.OfferVeNCryptAsync([258], 258);
            await s.SendAsync(1);
            await using var tls = new SslStream(s);
            await Assert.ThrowsAnyAsync<Exception>(() => tls.AuthenticateAsServerAsync(certificate));
        }, callbacks);
        Assert.Equal(["no-identity"], callbacks.Calls);
    }

    [Theory]
    [InlineData(new uint[] { 258, 262, 261, 260 }, 260u)]
    [InlineData(new uint[] { 257, 262, 261 }, 261u)]
    [InlineData(new uint[] { 259, 262, 256 }, 262u)]
    public async Task X509_signs_in_after_the_identity_is_trusted(uint[] subtypes, uint expected)
    {
        using var certificate = CreateCertificate();
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            await s.OfferVeNCryptAsync(subtypes, expected);
            await s.SendAsync(1);
            await using var tls = new SslStream(s, leaveInnerStreamOpen: true);
            await tls.AuthenticateAsServerAsync(certificate);
            if (expected == 261)
            {
                await tls.SendAsync(Challenge);
                await tls.ReceiveAsync(16);
            }
            if (expected == 262)
            {
                await tls.ExpectAsync([.. VncTest.U32(4, 6), .. "usersecret"u8]);
            }
            await tls.SendAsync(VncTest.U32(0));
            await tls.ExpectAsync(1);
            await tls.SendAsync(5, 6, 7);
        });
        var callbacks = new VncTestCallbacks();

        await using var connection = await server.OpenAsync(callbacks);

        Assert.Equal(expected switch
        {
            260 => ["verify"],
            261 => ["verify", "password"],
            _ => ["verify", "login"],
        }, callbacks.Calls);
        Assert.Equal(new("vnc-x509", Convert.ToBase64String(certificate.GetCertHash(HashAlgorithmName.SHA256)).TrimEnd('=')), callbacks.Identity);
        Assert.Equal(VncProtection.EncryptedVerified, connection.Protection);
        await connection.PlayPageAsync();
        Assert.Equal([5, 6, 7], await connection.ReadPageAsync(3));
        await server.Script;
    }

    [Fact]
    public async Task X509_untrusted_server_gets_no_credentials()
    {
        using var certificate = CreateCertificate();
        var callbacks = new VncTestCallbacks { TrustServer = false };
        await FailsAsync(VncError.ServerNotTrusted, async s =>
        {
            await s.OfferVeNCryptAsync([262], 262);
            await s.SendAsync(1);
            await using var tls = new SslStream(s);
            await tls.AuthenticateAsServerAsync(certificate);
            await tls.ExpectClosedAsync();
        }, callbacks);
        Assert.Equal(["verify"], callbacks.Calls);
    }

    [Theory]
    [InlineData("")] // Blocked on the version.
    [InlineData("tls")] // Blocked in the synchronous TLS handshake.
    public async Task Cancellation_ends_a_blocked_read(string stage)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(VncTest.Ct);
        var reached = new TaskCompletionSource();
        await using var server = await VncFakeServer.StartAsync(async s =>
        {
            if (stage == "tls")
            {
                await s.OfferVeNCryptAsync([258], 258);
                await s.SendAsync(1);
                await s.ReceiveAsync(5); // ClientHello, never answered.
            }
            reached.SetResult();
        });
        var open = server.OpenAsync(new VncTestCallbacks(), cts.Token);
        await reached.Task.WaitAsync(VncTest.Timeout, VncTest.Ct);

        var watch = Stopwatch.StartNew();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => open);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.False(server.Client.CanRead);
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Schannel needs the key in a key container, which only a PFX import gives.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
