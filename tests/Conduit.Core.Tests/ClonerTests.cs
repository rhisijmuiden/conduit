using System.Collections;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Conduit.Core.Model;
using Conduit.Core.Serialization;

namespace Conduit.Core.Tests;

public sealed class ClonerTests
{
    private static byte[] Json(ConnectionDocument d) => JsonSerializer.SerializeToUtf8Bytes(d, ConduitJsonContext.Default.ConnectionDocument);

    private static ConnectionDocument JsonClone(ConnectionDocument d) =>
        JsonSerializer.Deserialize(Json(d), ConduitJsonContext.Default.ConnectionDocument)!;

    [Fact]
    public void Clone_copies_every_property()
    {
        var doc = ModelFiller.Fill<ConnectionDocument>();
        var clone = Cloner.Clone(doc);
        Assert.Equal(Json(doc), Json(clone));
    }

    [Fact]
    public void Clone_matches_json_roundtrip_for_nulls()
    {
        var doc = ModelFiller.Fill<ConnectionDocument>();
        var folder = doc.Root.Folders[0];
        folder.Name = null!;
        folder.Hosts = null!;
        folder.Credentials = null!;
        folder.Gateway.Credentials = null!;
        var host = doc.Root.Hosts[0];
        host.Rdp = null!;
        host.Ssh = null!;
        host.Gateway = null!;
        host.Address = null!;
        doc.Root.Hosts.Add(null!);
        doc.Vault[0].Name = null!;
        doc.Settings = null!;
        doc.KnownHosts[0].Fingerprint = null!;
        doc.MasterNodeIds = null!;
        doc.MasterGroupIds = null!;
        doc.Groups[0].Name = null!;
        doc.Groups[0].HostIds = null!;

        Assert.Equal(Json(JsonClone(doc)), Json(Cloner.Clone(doc)));
    }

    [Fact]
    public void Clone_shares_no_mutable_object_with_the_source()
    {
        var doc = ModelFiller.Fill<ConnectionDocument>();
        var source = Objects(doc);
        foreach (var o in Objects(Cloner.Clone(doc)))
            Assert.DoesNotContain(o, source);
    }

    [Fact]
    public void Node_and_credential_clones_are_deep()
    {
        var host = ModelFiller.Fill<HostEntry>();
        var hostClone = Cloner.Clone(host);
        Assert.Equal(JsonSerializer.Serialize(host, ConduitJsonContext.Default.HostEntry),
            JsonSerializer.Serialize(hostClone, ConduitJsonContext.Default.HostEntry));
        Assert.NotSame(host.Credentials.Inline, hostClone.Credentials.Inline);

        var cred = ModelFiller.Fill<Credential>();
        Assert.Equal(JsonSerializer.Serialize(cred, ConduitJsonContext.Default.Credential),
            JsonSerializer.Serialize(Cloner.Clone(cred), ConduitJsonContext.Default.Credential));
    }

    /// <summary>All model objects and lists reachable from <paramref name="root"/> (strings and values excluded).</summary>
    internal static HashSet<object> Objects(object root)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<object>([root]);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            if (!seen.Add(o)) continue;
            if (o is IList list)
            {
                foreach (var item in list)
                    if (item is not null && item is not string && !item.GetType().IsValueType) stack.Push(item);
                continue;
            }
            foreach (var p in ModelFiller.Properties(o.GetType()))
                if (p.GetValue(o) is { } v && v is not string && !v.GetType().IsValueType) stack.Push(v);
        }
        return seen;
    }
}
