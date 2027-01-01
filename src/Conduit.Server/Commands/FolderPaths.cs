using Conduit.Core.Model;

namespace Conduit.Server.Commands;

/// <summary>Folders as <c>/Acme/Servers</c>; <c>/</c> is everything.</summary>
internal static class FolderPaths
{
    /// <summary>
    /// The folders with this path or id. More than one when names are used twice; a name can also contain a slash.
    /// </summary>
    public static List<Folder> Find(Folder root, string text)
    {
        var found = new List<Folder>();
        if (Guid.TryParse(text, out var id))
        {
            found.AddRange(DocumentQueries.PreOrder(root, includeRoot: true).Where(f => f.Id == id));
            return found;
        }
        if (!text.StartsWith('/'))
            return found;
        Walk(root, text.TrimEnd('/'));
        return found;

        void Walk(Folder folder, string rest)
        {
            if (rest.Length == 0)
            {
                found.Add(folder);
                return;
            }
            foreach (var child in folder.Folders)
            {
                var step = "/" + child.Name;
                if (rest.StartsWith(step, StringComparison.Ordinal) && (rest.Length == step.Length || rest[step.Length] == '/'))
                    Walk(child, rest[step.Length..]);
            }
        }
    }

    /// <summary>The path of every folder, for output.</summary>
    public static Dictionary<Guid, string> All(Folder root)
    {
        var result = new Dictionary<Guid, string> { [root.Id] = "/" };
        Walk(root, "");
        return result;

        void Walk(Folder folder, string path)
        {
            foreach (var child in folder.Folders)
            {
                var childPath = $"{path}/{Clean(child.Name)}";
                result[child.Id] = childPath;
                Walk(child, childPath);
            }
        }
    }

    /// <summary>Names come from a file: no control characters to the terminal.</summary>
    private static string Clean(string name) => string.Concat(name.Select(c => char.IsControl(c) ? '?' : c));
}
