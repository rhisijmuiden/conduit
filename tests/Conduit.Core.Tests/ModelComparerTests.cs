using System.Reflection;
using System.Text.Json;
using Conduit.Core.Model;
using Conduit.Core.Serialization;

namespace Conduit.Core.Tests;

public sealed class ModelComparerTests
{
    /// <summary>Every property path below a node's own settings (folder children excluded).</summary>
    private static IEnumerable<PropertyInfo[]> Paths(Type type, PropertyInfo[] prefix)
    {
        foreach (var p in ModelFiller.Properties(type))
        {
            if (type == typeof(Folder) && p.Name is nameof(Folder.Folders) or nameof(Folder.Hosts)) continue;
            var path = prefix.Append(p).ToArray();
            yield return path;
            if (ModelFiller.IsModelType(p.PropertyType))
                foreach (var sub in Paths(p.PropertyType, path))
                    yield return sub;
        }
    }

    public static TheoryData<string> HostPaths() => [.. Paths(typeof(HostEntry), []).Select(Name)];

    public static TheoryData<string> FolderPaths() => [.. Paths(typeof(Folder), []).Select(Name)];

    private static string Name(PropertyInfo[] path) => string.Join('.', path.Select(p => p.Name));

    /// <summary>Changes the value at <paramref name="path"/> (to another value, or to null when <paramref name="toNull"/>).</summary>
    private static void Change(object root, string path, bool toNull)
    {
        var names = path.Split('.');
        var target = root;
        foreach (var n in names[..^1])
            target = target.GetType().GetProperty(n)!.GetValue(target)!;
        var p = target.GetType().GetProperty(names[^1])!;
        p.SetValue(target, toNull ? null : ModelFiller.ValueFor(p.PropertyType, p.GetValue(target), 1));
    }

    private static bool CanBeNull(object root, string path)
    {
        var names = path.Split('.');
        var type = root.GetType();
        PropertyInfo p = null!;
        foreach (var n in names)
        {
            p = type.GetProperty(n)!;
            type = p.PropertyType;
        }
        return !p.PropertyType.IsValueType || Nullable.GetUnderlyingType(p.PropertyType) is not null;
    }

    private static string HostJson(HostEntry h) => JsonSerializer.Serialize(h, ConduitJsonContext.Default.HostEntry);

    [Theory]
    [MemberData(nameof(HostPaths))]
    public void Host_change_is_seen(string path)
    {
        var a = ModelFiller.Fill<HostEntry>();
        Assert.True(ModelComparer.SameOwnContent(a, Cloner.Clone(a)));

        var b = Cloner.Clone(a);
        Change(b, path, toNull: false);
        Assert.NotEqual(HostJson(a), HostJson(b));
        Assert.False(ModelComparer.SameOwnContent(a, b));

        if (CanBeNull(a, path))
        {
            var c = Cloner.Clone(a);
            Change(c, path, toNull: true);
            Assert.False(ModelComparer.SameOwnContent(a, c));
            Assert.False(ModelComparer.SameOwnContent(c, a));
            Assert.True(ModelComparer.SameOwnContent(c, SameReferences(c)));
        }
    }

    [Theory]
    [MemberData(nameof(FolderPaths))]
    public void Folder_change_is_seen(string path)
    {
        var a = ModelFiller.Fill<Folder>();
        var b = Cloner.Clone(a);
        Change(b, path, toNull: false);
        Assert.False(ModelComparer.SameOwnContent(a, b));

        if (CanBeNull(a, path))
        {
            var c = Cloner.Clone(a);
            Change(c, path, toNull: true);
            Assert.False(ModelComparer.SameOwnContent(a, c));
        }
    }

    [Fact]
    public void Folder_children_are_ignored()
    {
        var a = ModelFiller.Fill<Folder>();
        var b = Cloner.Clone(a);
        b.Folders.Clear();
        b.Hosts[0].Name = "changed";
        Assert.True(ModelComparer.SameOwnContent(a, b));
    }

    /// <summary>A new host that shares the (possibly null) sub-objects, so nulls stay nulls.</summary>
    private static HostEntry SameReferences(HostEntry h) => new()
    {
        Id = h.Id, Name = h.Name, Address = h.Address, Port = h.Port, Protocol = h.Protocol,
        Credentials = h.Credentials, Gateway = h.Gateway, Rdp = h.Rdp, Ssh = h.Ssh, Vnc = h.Vnc, Notes = h.Notes,
    };
}
