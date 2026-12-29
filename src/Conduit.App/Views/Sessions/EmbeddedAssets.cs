using System.IO;

namespace Conduit.App.Views.Sessions;

/// <summary>Embedded page files (<c>terminal/...</c>, <c>vnc/...</c>) and the messages that carry bytes to those pages.</summary>
internal static class EmbeddedAssets
{
    private static readonly HashSet<string> Names =
        new(typeof(EmbeddedAssets).Assembly.GetManifestResourceNames(), StringComparer.Ordinal);

    /// <summary>
    /// Resource name for the path of a request, or null when there is none. Only exact names of embedded files match;
    /// anything that tries to leave the folder (<c>..</c>, backslashes, escapes) is refused before the lookup.
    /// </summary>
    public static string? Resolve(string prefix, string absolutePath)
    {
        if (absolutePath.Length < 2 || absolutePath[0] != '/' || absolutePath.AsSpan().ContainsAny('\\', '%', ':')) return null;
        var path = absolutePath[1..];
        if (path.Split('/').Any(part => part is "" or "." or "..")) return null;
        var name = prefix + path;
        return Names.Contains(name) ? name : null;
    }

    public static Stream Open(string name) => typeof(EmbeddedAssets).Assembly.GetManifestResourceStream(name)!;

    public static string ContentType(string name) => Path.GetExtension(name) switch
    {
        ".html" => "text/html",
        ".js" => "text/javascript",
        ".css" => "text/css",
        _ => "application/octet-stream",
    };

    /// <summary>
    /// <c>{"t":"&lt;type&gt;","d":"&lt;base64&gt;"}</c> written in one string allocation (base64 needs no JSON escaping).
    /// Hot path under heavy output; the reflection serializer cost ~3x more per batch.
    /// </summary>
    /// <param name="type">A plain word, not escaped.</param>
    public static string BytesMessage(string type, ReadOnlySpan<byte> data)
    {
        const string start = "{\"t\":\"";
        const string middle = "\",\"d\":\"";
        const string end = "\"}";
        var base64Length = checked((data.Length + 2) / 3 * 4);
        return string.Create(start.Length + type.Length + middle.Length + base64Length + end.Length,
            new BytesAndType(data, type), static (chars, state) =>
            {
                start.CopyTo(chars);
                chars = chars[start.Length..];
                state.Type.CopyTo(chars);
                chars = chars[state.Type.Length..];
                middle.CopyTo(chars);
                chars = chars[middle.Length..];
                Convert.TryToBase64Chars(state.Data, chars, out var written);
                end.CopyTo(chars[written..]);
            });
    }

    private readonly ref struct BytesAndType(ReadOnlySpan<byte> data, string type)
    {
        public readonly ReadOnlySpan<byte> Data = data;
        public readonly string Type = type;
    }
}
