using System.Globalization;
using System.Net;
using System.Net.Sockets;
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
        address is null || address.Trim() is var a && a.Length <= MaxLength && !a.Any(c => IsHidden(c) || char.IsWhiteSpace(c)) && !IsOddNumber(a);

    /// <summary>
    /// "host:port" to show in a question. Hidden characters become visible, and a name with other letters than a-z also
    /// gets the form the network uses. So does an IPv4 address in an unusual notation.
    /// </summary>
    public static string Display(string? address, int port)
    {
        var text = new StringBuilder();
        foreach (var c in address ?? string.Empty) text.Append(IsHidden(c) ? '\uFFFD' : c);
        if (address is not null && address.Contains(':') && !address.StartsWith('[')) text.Insert(0, '[').Append(']');
        text.Append(':').Append(port.ToString(CultureInfo.InvariantCulture));
        if (address is not null && !Ascii.IsValid(address)) text.Append(" (").Append(NetworkForm(address)).Append(')');
        else if (address is not null && IsOddNumber(address.Trim())) text.Append(" (").Append(RealNumber(address)).Append(')');
        return text.ToString();
    }

    /// <summary>
    /// An IPv4 address not written as four plain numbers. The network reads 10.1.2.010 as 10.1.2.8 (octal), and also takes
    /// 127.2, 0x7f.0.0.1 and 2130706433. A name whose last part is a number is always such an address.
    /// </summary>
    private static bool IsOddNumber(string address)
    {
        var text = address.TrimEnd('.');
        if (text.Contains(':'))
        {
            if (!text.Contains('.')) return false;                    // IPv6
            text = text[(text.LastIndexOf(':') + 1)..].TrimEnd(']');   // IPv6 that ends in an IPv4 address
        }
        var last = text[(text.LastIndexOf('.') + 1)..];
        var isNumber = last.Length > 0 && (last.All(char.IsAsciiDigit)
            || (last.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && last[2..].All(char.IsAsciiHexDigit)));
        return isNumber && !(IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() == text);
    }

    private static string RealNumber(string address) =>
        IPAddress.TryParse(address.Trim().TrimEnd('.'), out var ip) ? ip.ToString() : "?";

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
