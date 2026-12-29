using System.Globalization;
using System.Text;

namespace Conduit.App.Services;

/// <summary>Text from a shared file or a server, made safe to show: it must not hide, reorder or flood what the user reads.</summary>
public static class DisplayText
{
    /// <summary>
    /// Drops control and invisible formatting characters (escape sequences, right-to-left overrides, zero-width
    /// characters) and cuts at <paramref name="maxLength"/>. Line breaks become spaces unless <paramref name="keepLines"/>.
    /// </summary>
    public static string Clean(string? text, int maxLength = 200, bool keepLines = false)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var clean = new StringBuilder(Math.Min(text.Length, maxLength + 1));
        foreach (var c in text)
        {
            if (clean.Length >= maxLength) return clean.Append('…').ToString();
            if (c == '\n') clean.Append(keepLines ? '\n' : ' ');
            else if (!IsHidden(c)) clean.Append(c);
        }
        return clean.ToString();
    }

    private static bool IsHidden(char c) => char.GetUnicodeCategory(c)
        is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
