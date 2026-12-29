using Conduit.Core.Model;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;

namespace Conduit.Core.Tests;

public sealed class KnownHostTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("conduit-tests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Unknown_then_trusted_then_mismatch()
    {
        var doc = new ConnectionDocument();
        Assert.Equal(HostKeyStatus.Unknown, doc.CheckHostKey("Lnx01.acme.local", 22, "ssh-ed25519", "abc"));

        doc.TrustHostKey("Lnx01.acme.local", 22, "ssh-ed25519", "SHA256:abc=");
        Assert.Equal(HostKeyStatus.Trusted, doc.CheckHostKey(" lnx01.ACME.local ", 22, "ssh-ed25519", "abc"));
        Assert.Equal(HostKeyStatus.Mismatch, doc.CheckHostKey("lnx01.acme.local", 22, "ssh-ed25519", "xyz"));

        // Another port is another server.
        Assert.Equal(HostKeyStatus.Unknown, doc.CheckHostKey("lnx01.acme.local", 2222, "ssh-ed25519", "abc"));
    }

    [Fact]
    public void Another_key_type_is_a_mismatch_and_names_the_stored_key()
    {
        var doc = new ConnectionDocument();
        doc.TrustHostKey("h", 22, "ssh-ed25519", "abc");

        Assert.Equal(HostKeyStatus.Mismatch, doc.CheckHostKey("h", 22, "ecdsa-sha2-nistp256", "xyz", out var stored));
        Assert.Equal("ssh-ed25519", stored!.KeyType);
        Assert.Equal("abc", stored.Fingerprint);
    }

    [Fact]
    public void Same_key_under_another_algorithm_name_stays_trusted()
    {
        var doc = new ConnectionDocument();
        doc.TrustHostKey("h", 22, "rsa-sha2-256", "abc");
        Assert.Equal(HostKeyStatus.Trusted, doc.CheckHostKey("h", 22, "rsa-sha2-512", "abc", out var stored));
        Assert.Null(stored);
    }

    [Fact]
    public void Replacing_the_key_drops_the_old_type_but_not_other_servers()
    {
        var doc = new ConnectionDocument();
        doc.TrustHostKey("h", 22, "ssh-ed25519", "old");
        doc.TrustHostKey("h", 2222, "ssh-ed25519", "other");
        doc.TrustHostKey("h", 22, "rsa-sha2-512", "new");

        Assert.Equal(HostKeyStatus.Trusted, doc.CheckHostKey("h", 22, "rsa-sha2-512", "new"));
        Assert.Equal(HostKeyStatus.Mismatch, doc.CheckHostKey("h", 22, "ssh-ed25519", "old"));
        Assert.Equal(HostKeyStatus.Trusted, doc.CheckHostKey("h", 2222, "ssh-ed25519", "other"));
    }

    [Fact]
    public void Trust_replaces_existing_key()
    {
        var doc = new ConnectionDocument();
        doc.TrustHostKey("h", 22, "ssh-ed25519", "old");
        doc.TrustHostKey("h", 22, "ssh-ed25519", "new");
        Assert.Single(doc.KnownHosts);
        Assert.Equal(HostKeyStatus.Trusted, doc.CheckHostKey("h", 22, "ssh-ed25519", "new"));
    }

    [Fact]
    public async Task Known_hosts_survive_save_and_export()
    {
        var s = new Sample();
        s.Doc.TrustHostKey("lnx01", 22, "ssh-ed25519", "fp");
        var path = Path.Combine(_dir, "k.cdx");
        await ConnectionFile.SaveAsync(path, s.Doc, "master".AsMemory(), TestContext.Current.CancellationToken);
        var loaded = await ConnectionFile.LoadAsync(path, "master".AsMemory(), TestContext.Current.CancellationToken);
        Assert.Equal(HostKeyStatus.Trusted, loaded.CheckHostKey("lnx01", 22, "ssh-ed25519", "fp"));

        var shared = MasterExport.CreateShareable(loaded, new ExportOptions());
        Assert.Equal(HostKeyStatus.Trusted, shared.CheckHostKey("lnx01", 22, "ssh-ed25519", "fp"));
    }
}
