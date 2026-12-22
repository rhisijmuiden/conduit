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

        // Other port or key type is a different entry.
        Assert.Equal(HostKeyStatus.Unknown, doc.CheckHostKey("lnx01.acme.local", 2222, "ssh-ed25519", "abc"));
        Assert.Equal(HostKeyStatus.Unknown, doc.CheckHostKey("lnx01.acme.local", 22, "ssh-rsa", "abc"));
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
