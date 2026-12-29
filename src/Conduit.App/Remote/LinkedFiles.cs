using System.IO;

namespace Conduit.App.Remote;

/// <summary>Names of the files that are linked to a server: <c>Documents\Conduit\conduit.example.com.cdx</c>.</summary>
public static class LinkedFiles
{
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Conduit");

    public static string PathFor(string folder, Uri address) => Path.Combine(folder, FileNameFor(address) + ".cdx");

    /// <summary>The first name that is not taken: <c>conduit.example.com (2).cdx</c> and so on.</summary>
    public static string FreePathFor(string folder, Uri address)
    {
        var path = PathFor(folder, address);
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{FileNameFor(address)} ({i}).cdx");
        return path;
    }

    /// <summary>IdnHost is ASCII, so look-alike letters show as punycode. An IPv6 address has characters Windows refuses.</summary>
    private static string FileNameFor(Uri address) =>
        string.Concat(address.IdnHost.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '_'));
}
