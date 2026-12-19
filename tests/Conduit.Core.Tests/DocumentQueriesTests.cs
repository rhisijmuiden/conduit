using Conduit.Core.Model;

namespace Conduit.Core.Tests;

public sealed class DocumentQueriesTests
{
    /// <summary>Reference pre-order walk (the obvious recursive version).</summary>
    private static IEnumerable<Folder> Recursive(Folder f)
    {
        foreach (var c in f.Folders)
        {
            yield return c;
            foreach (var d in Recursive(c)) yield return d;
        }
    }

    private static ConnectionDocument Deep()
    {
        var s = new Sample();
        // Extra nesting: Acme/Servers/Deep1/Deep2 with hosts at every level.
        var deep2 = new Folder { Name = "Deep2", Hosts = [new HostEntry { Name = "d2" }] };
        var deep1 = new Folder { Name = "Deep1", Folders = [deep2], Hosts = [new HostEntry { Name = "d1" }] };
        s.Servers.Folders.Add(deep1);
        s.Doc.Root.Hosts.Add(new HostEntry { Name = "at-root" });
        s.Doc.Root.Folders.Add(new Folder { Name = "Empty" });
        return s.Doc;
    }

    [Fact]
    public void EnumerateFolders_is_pre_order_without_root()
    {
        var doc = Deep();
        Assert.Equal(Recursive(doc.Root).Select(f => f.Name), doc.EnumerateFolders().Select(f => f.Name));
        Assert.Equal(["Acme", "Servers", "Deep1", "Deep2", "Lab", "Empty"], doc.EnumerateFolders().Select(f => f.Name));
    }

    [Fact]
    public void EnumerateHosts_walks_root_first_then_pre_order()
    {
        var doc = Deep();
        var expected = new[] { doc.Root }.Concat(Recursive(doc.Root))
            .SelectMany(f => f.Hosts.Select(h => (h.Name, Parent: f.Name)));
        Assert.Equal(expected, doc.EnumerateHosts().Select(x => (x.Host.Name, Parent: x.Parent.Name)));
    }

    [Fact]
    public void Find_returns_nodes_at_every_depth()
    {
        var doc = Deep();
        foreach (var (host, _) in doc.EnumerateHosts())
            Assert.Same(host, doc.FindHost(host.Id));
        foreach (var folder in doc.EnumerateFolders())
            Assert.Same(folder, doc.FindFolder(folder.Id));
        Assert.Same(doc.Root, doc.FindFolder(doc.Root.Id));
        Assert.Null(doc.FindHost(Guid.NewGuid()));
        Assert.Null(doc.FindFolder(Guid.NewGuid()));
        Assert.Null(doc.FindHost(doc.Root.Folders[0].Id));   // a folder id is not a host
        Assert.Null(doc.FindFolder(doc.Root.Hosts[0].Id));
    }

    [Fact]
    public void CountCredentialUsage_counts_each_node_once()
    {
        var s = new Sample();
        // Acme uses AdmAcme (connection) and GwAcme (gateway). Make dc01 use AdmAcme for both.
        s.Dc01.Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = s.AdmAcme.Id };
        s.Dc01.Gateway.Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = s.AdmAcme.Id };
        // A vault id on a non-Vault ref does not count.
        s.Lab.Credentials = new CredentialRef { Mode = CredentialMode.Ask, VaultId = s.SshKey.Id };
        s.Doc.Root.Gateway.Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = s.GwAcme.Id };

        var usage = s.Doc.CountCredentialUsage();

        Assert.Equal(2, usage[s.AdmAcme.Id]);   // Acme + dc01 (once, although it uses it twice)
        Assert.Equal(2, usage[s.GwAcme.Id]);    // Acme gateway + root gateway
        Assert.False(usage.ContainsKey(s.SshKey.Id));
    }
}
