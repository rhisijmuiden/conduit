using System.Globalization;
using System.Text;

namespace Conduit.Core.Model;

/// <summary>
/// Addresses from a shared file or a server. What the user reads must be what Conduit connects to: a NUL ends an address
/// for the network, and an invisible character or a foreign letter that looks the same makes it another one.
/// </summary>
public static class HostAddress
{
    private const int MaxLength = 255;   // longer than any host name

    /// <summary>False when the address could read as another one. An empty address is fine: it cannot be used.</summary>
    public static bool IsReadable(string? address) =>
        address is null || address.Trim() is var a && a.Length <= MaxLength && !a.Any(c => IsHidden(c) || char.IsWhiteSpace(c));

    /// <summary>
    /// "host:port" to show in a question. Hidden characters become visible, and a name with other letters than a-z also
    /// gets the form the network uses.
    /// </summary>
    public static string Display(string? address, int port)
    {
        var text = new StringBuilder();
        foreach (var c in address ?? string.Empty) text.Append(IsHidden(c) ? '\uFFFD' : c);
        text.Append(':').Append(port.ToString(CultureInfo.InvariantCulture));
        if (address is not null && !Ascii.IsValid(address)) text.Append(" (").Append(NetworkForm(address)).Append(')');
        return text.ToString();
    }

    private static string NetworkForm(string address)
    {
        try
        {
            return new IdnMapping().GetAscii(address.Trim());
        }
        catch (ArgumentException)
        {
            return "?";
        }
    }

    private static bool IsHidden(char c) => char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse
        || c is '\u115F' or '\u1160' or '\u3164' or '\uFFA0' or (>= '\uFE00' and <= '\uFE0F');   // fillers and variation selectors
}
