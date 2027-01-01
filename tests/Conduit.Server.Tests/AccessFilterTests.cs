using System.Text;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Resolution;
using Conduit.Server.Access;

namespace Conduit.Server.Tests;

public class AccessFilterTests
{
    private static readonly Guid GroupA = Guid.NewGuid();
    private static readonly Guid GroupB = Guid.NewGuid();

    private static RemoteConnections? Filter(RemoteConnections all, params FolderGrant[] grants) =>
        AccessFilter.Filter(all, grants, new HashSet<Guid> { GroupA }, isAdmin: false);

    [Fact]
    public void Without_a_matching_group_there_is_nothing()
    {
        var s = new Sample();
        Assert.Null(Filter(s.Shared()));
        Assert.Null(Filter(s.Shared(), new FolderGrant(s.Acme.Id, GroupB, AccessLevel.Manage)));
        Assert.Null(Filter(s.Shared(), new FolderGrant(Guid.NewGuid(), GroupA, AccessLevel.Manage)));
        Assert.Null(AccessFilter.Filter(s.Shared(), [new FolderGrant(s.Acme.Id, GroupA, AccessLevel.Connect)], new HashSet<Guid>(), false));
    }

    [Fact]
    public void A_grant_gives_the_subtree_and_hides_siblings()
    {
        var s = new Sample();
        var result = Filter(s.Shared(), new FolderGrant(s.Acme.Id, GroupA, AccessLevel.Connect))!;

        var acme = Assert.Single(result.Root.Folders);
        Assert.Equal(s.Acme.Id, acme.Id);
        Assert.Equal("acme notes", acme.Notes);
        Assert.Equal([s.Dc01.Id], acme.Hosts.Select(h => h.Id));
        Assert.Equal([s.App01.Id, s.Lnx01.Id], acme.Folders.Single().Hosts.Select(h => h.Id));
        Assert.Equal(["ADM Acme", "GW Acme"], result.Accounts.Select(a => a.Name).Order());
        Assert.Equal(["key-lnx01"], result.KnownHosts.Select(k => k.Fingerprint));
    }

    [Fact]
    public void A_folder_above_only_has_its_name_and_the_settings_that_are_inherited()
    {
        var s = new Sample();
        var result = Filter(s.Shared(), new FolderGrant(s.Servers.Id, GroupA, AccessLevel.Connect))!;

        var acme = Assert.Single(result.Root.Folders);
        Assert.Equal("Acme", acme.Name);
        Assert.Null(acme.Notes);
        Assert.Empty(acme.Hosts);
        Assert.Equal(s.AdmAcme.Id, acme.Credentials.VaultId);
        Assert.Equal("gw.example.com", acme.Gateway.Host);
        Assert.Equal(s.GwAcme.Id, acme.Gateway.Credentials.VaultId);
    }

    [Fact]
    public void Settings_that_no_visible_host_inherits_stay_hidden()
    {
        var s = new Sample();
        s.Servers.Hosts.Remove(s.App01);   // only SSH is left: no gateway
        s.Lnx01.Credentials.Mode = CredentialMode.Ask;
        var result = Filter(s.Shared(), new FolderGrant(s.Servers.Id, GroupA, AccessLevel.Connect))!;

        var acme = result.Root.Folders.Single();
        Assert.Equal(CredentialMode.Inherit, acme.Credentials.Mode);
        Assert.Equal(GatewayMode.Inherit, acme.Gateway.Mode);
        Assert.Null(acme.Gateway.Host);
        Assert.Equal(CredentialMode.Inherit, acme.Gateway.Credentials.Mode);
        Assert.Empty(result.Accounts);
    }

    [Fact]
    public void The_highest_level_wins_and_covers_the_subtree()
    {
        var s = new Sample();
        var groups = new HashSet<Guid> { GroupA, GroupB };
        FolderGrant[] grants =
        [
            new(s.Acme.Id, GroupA, AccessLevel.Edit),
            new(s.Acme.Id, GroupB, AccessLevel.Connect),
            new(s.Servers.Id, GroupA, AccessLevel.Connect),
            new(s.Lab.Id, GroupA, AccessLevel.Connect),
            new(s.Lab.Id, GroupB, AccessLevel.Manage),
        ];
        var levels = AccessFilter.Levels(s.Doc.Root, grants, groups, isAdmin: false);

        Assert.Equal(AccessLevel.Edit, levels[s.Acme.Id]);
        Assert.Equal(AccessLevel.Edit, levels[s.Servers.Id]);
        Assert.Equal(AccessLevel.Manage, levels[s.Lab.Id]);
        Assert.False(levels.ContainsKey(s.Doc.Root.Id));
        Assert.All(AccessFilter.Levels(s.Doc.Root, [], groups, isAdmin: true).Values, l => Assert.Equal(AccessLevel.Manage, l));
    }

    [Fact]
    public void An_admin_sees_every_folder_without_a_grant()
    {
        var s = new Sample();
        var result = AccessFilter.Filter(s.Shared(), [], new HashSet<Guid>(), isAdmin: true)!;
        Assert.Equal(4, result.ToMaster().EnumerateHosts().Count());
        Assert.Equal(3, result.Accounts.Count);
        Assert.Equal(2, result.KnownHosts.Count);
    }

    [Fact]
    public void The_input_is_not_changed()
    {
        var s = new Sample();
        var all = s.Shared();
        var before = RemoteJson.Serialize(all);
        var result = Filter(all, new FolderGrant(s.Servers.Id, GroupA, AccessLevel.Connect))!;
        result.Root.Folders[0].Folders[0].Hosts.Clear();
        Assert.Equal(before, RemoteJson.Serialize(all));
    }

    /// <summary>
    /// Review Focus 2. Random trees with every combination of settings: each visible host must connect exactly as in
    /// the full tree, and nothing of a hidden host or folder may leak.
    /// </summary>
    [Fact]
    public void Every_visible_host_resolves_as_in_the_full_tree()
    {
        int fromHidden = 0, gatewayFromHidden = 0, gatewayAccountPastGateway = 0;
        for (var seed = 0; seed < 2000; seed++)
        {
            var random = new Random(seed);
            var tree = new RandomTree(random);
            var folders = DocumentQueries.PreOrder(tree.All.Root, includeRoot: true).ToList();
            var grants = Enumerable.Range(0, random.Next(1, 4)).Select(_ => new FolderGrant(
                folders[random.Next(folders.Count)].Id, random.Next(4) == 0 ? GroupB : GroupA, (AccessLevel)random.Next(1, 4))).ToList();

            var result = AccessFilter.Filter(tree.All, grants, new HashSet<Guid> { GroupA }, isAdmin: false);
            var levels = AccessFilter.Levels(tree.All.Root, grants, new HashSet<Guid> { GroupA }, isAdmin: false);
            Assert.Equal(levels.Count == 0, result is null);
            if (result is null) continue;

            var full = tree.All.ToMaster();
            var filtered = RemoteJson.DeserializeConnections(RemoteJson.Serialize(result)).ToMaster();
            var expectedHosts = full.EnumerateHosts().Where(x => levels.ContainsKey(x.Parent.Id)).Select(x => x.Host.Id).ToList();
            Assert.Equal(expectedHosts, filtered.EnumerateHosts().Select(x => x.Host.Id));

            var used = new HashSet<(Guid, string)>();
            foreach (var id in expectedHosts)
            {
                var a = ConnectionResolver.Resolve(full, id);
                var b = ConnectionResolver.Resolve(filtered, id);
                Assert.True(Describe(a) == Describe(b), $"seed {seed}: {Describe(a)} <> {Describe(b)}");

                if (Hidden(a.Credentials.SourceFolderId)) { fromHidden++; used.Add((a.Credentials.SourceFolderId!.Value, "account")); }
                if (Hidden(a.Gateway.SourceFolderId)) { gatewayFromHidden++; used.Add((a.Gateway.SourceFolderId!.Value, "gateway")); }
                if (a.Gateway.Credentials is { SourceFolderId: { } source } g && !ReferenceEquals(g, a.Credentials) && Hidden(source))
                {
                    used.Add((source, "gateway account"));
                    if (source != a.Gateway.SourceFolderId) gatewayAccountPastGateway++;
                }
            }

            foreach (var folder in DocumentQueries.PreOrder(filtered.Root, includeRoot: true).Where(f => !levels.ContainsKey(f.Id)))
            {
                Assert.Empty(folder.Hosts);
                Assert.Null(folder.Notes);
                Assert.True(folder.Credentials.Mode == CredentialMode.Inherit || used.Contains((folder.Id, "account")));
                Assert.True(folder.Gateway.Mode == GatewayMode.Inherit || used.Contains((folder.Id, "gateway")));
                Assert.True(folder.Gateway.Host is null || used.Contains((folder.Id, "gateway")));
                Assert.True(folder.Gateway.Credentials.Mode == CredentialMode.Inherit || used.Contains((folder.Id, "gateway account")));
            }

            // Every name in the tree is unique, so a hidden one may not be anywhere in the answer.
            var json = Encoding.UTF8.GetString(RemoteJson.Serialize(result));
            foreach (var (host, _) in full.EnumerateHosts().Where(x => !levels.ContainsKey(x.Parent.Id)))
            {
                Assert.DoesNotContain($"\"{host.Name}\"", json);
                Assert.DoesNotContain($"\"{host.Notes}\"", json);
            }
            var refs = DocumentQueries.PreOrder(filtered.Root, includeRoot: true)
                .SelectMany(f => f.Hosts.SelectMany(h => new[] { h.Credentials, h.Gateway.Credentials }).Concat([f.Credentials, f.Gateway.Credentials]))
                .Where(r => r.Mode == CredentialMode.Vault).Select(r => r.VaultId!.Value).ToHashSet();
            Assert.All(filtered.Vault, c => Assert.Contains(c.Id, refs));

            bool Hidden(Guid? folder) => folder is { } f && !levels.ContainsKey(f);
        }

        // The random trees really contain the difficult cases.
        Assert.True(fromHidden > 100, $"{fromHidden}");
        Assert.True(gatewayFromHidden > 100, $"{gatewayFromHidden}");
        Assert.True(gatewayAccountPastGateway > 100, $"{gatewayAccountPastGateway}");
    }

    private static string Describe(ResolvedConnection c) =>
        $"{c.Host.Id} {c.Address}:{c.Port} [{Describe(c.Credentials)}] gw {c.Gateway.Enabled} {c.Gateway.Host}:{c.Gateway.Port} "
        + $"{c.Gateway.BypassForLocal} {c.Gateway.SourceFolderId} [{Describe(c.Gateway.Credentials)}]";

    private static string Describe(ResolvedCredential? c) => c is null
        ? "none"
        : $"{c.Credential?.Id} {c.Credential?.Name} {c.Credential?.Username} {c.MustPrompt} {c.SourceDescription} {c.SourceFolderId} {c.Kind}";

    private sealed class RandomTree
    {
        private readonly Random _random;
        private int _next;

        public RemoteConnections All { get; }

        public RandomTree(Random random)
        {
            _random = random;
            All = new RemoteConnections { DocumentId = Id() };
            for (var i = 0; i < 6; i++)
                All.Accounts.Add(new RemoteAccount { Id = Id(), Name = Name("account"), Username = Name("user") });
            All.Root = Folder(0);
        }

        private Folder Folder(int depth)
        {
            var folder = new Folder { Id = Id(), Name = Name("folder"), Notes = Name("folder-notes"), Credentials = Reference(), Gateway = Gateway() };
            for (var i = _random.Next(3); i > 0; i--)
                folder.Hosts.Add(new HostEntry
                {
                    Id = Id(), Name = Name("host"), Address = Name("address"), Notes = Name("host-notes"),
                    Protocol = _random.Next(4) == 0 ? Protocol.Ssh : Protocol.Rdp, Credentials = Reference(), Gateway = Gateway(),
                });
            if (depth < 5)
                for (var i = _random.Next(depth == 0 ? 1 : 0, 3); i > 0; i--)
                    folder.Folders.Add(Folder(depth + 1));
            return folder;
        }

        private CredentialRef Reference() => _random.Next(10) switch
        {
            0 => new CredentialRef { Mode = CredentialMode.Ask, VaultId = All.Accounts[0].Id },   // a leftover id
            1 or 2 => new CredentialRef { Mode = CredentialMode.Vault, VaultId = All.Accounts[_random.Next(6)].Id },
            3 when _random.Next(5) == 0 => new CredentialRef { Mode = CredentialMode.Vault, VaultId = Id() },   // missing account
            _ => new CredentialRef(),
        };

        private GatewaySettings Gateway() => new()
        {
            Mode = _random.Next(10) switch { 0 => GatewayMode.Off, 1 or 2 => GatewayMode.On, _ => GatewayMode.Inherit },
            Host = _random.Next(2) == 0 ? Name("gateway") : null,
            Port = _random.Next(1, 1000),
            Credentials = Reference(),
            UseConnectionCredentials = _random.Next(4) == 0,
            BypassForLocal = _random.Next(2) == 0,
        };

        private string Name(string prefix) => $"{prefix}-{_next++}";

        private Guid Id()
        {
            var bytes = new byte[16];
            _random.NextBytes(bytes);
            return new Guid(bytes);
        }
    }
}
