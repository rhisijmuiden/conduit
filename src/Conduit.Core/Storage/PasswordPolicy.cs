namespace Conduit.Core.Storage;

/// <summary>
/// Refuses passwords that are long enough but guessed first: a well-known word with digits or symbols after it
/// ("Welkom2026!", "P@ssw0rd123"), a run ("1234567890") or a few repeated characters.
/// </summary>
public static class PasswordPolicy
{
    private const int MinDistinct = 5;

    private static readonly string[] CommonWords =
    [
        "password", "passwort", "passw", "wachtwoord", "welkom", "welkomwelkom", "welcome", "geheim", "secret", "letmein", "iloveyou",
        "admin", "administrator", "beheerder", "changeme", "default", "master", "masterpassword", "masterwachtwoord", "conduit",
        "qwerty", "qwertyuiop", "qwertyui", "azerty", "azertyuiop", "asdfghjkl", "zxcvbnm", "abcdefghij",
        "lente", "zomer", "herfst", "winter", "spring", "summer", "autumn",
        "januari", "februari", "maart", "april", "juni", "juli", "augustus", "september", "oktober", "november", "december",
        "january", "february", "march", "june", "july", "august", "october",
        "monkey", "dragon", "football", "voetbal", "sunshine", "princess", "superman", "batman", "test", "testtest",
    ];

    public static bool IsTooCommon(ReadOnlySpan<char> password)
    {
        if (password.IsEmpty) return true;
        if (IsRun(password) || CountDistinct(password) < MinDistinct) return true;

        // Drop digits and symbols around the word, then undo the usual substitutions.
        var start = 0;
        var end = password.Length;
        while (end > start && !char.IsLetter(password[end - 1])) end--;
        while (start < end && !char.IsLetter(password[start])) start++;
        var word = new char[end - start];
        try
        {
            for (var i = 0; i < word.Length; i++)
                word[i] = Plain(char.ToLowerInvariant(password[start + i]));
            foreach (var common in CommonWords)
                if (word.AsSpan().SequenceEqual(common))
                    return true;
            return false;
        }
        finally
        {
            Array.Clear(word);
        }
    }

    /// <summary>Every character follows the one before it, up or down ("abcdefghij", "9876543210", "1234567890").</summary>
    private static bool IsRun(ReadOnlySpan<char> text)
    {
        bool up = true, down = true;
        for (var i = 1; i < text.Length; i++)
        {
            var (a, b) = (text[i - 1], text[i]);
            up &= b == a + 1 || (a == '9' && b == '0');
            down &= b == a - 1 || (a == '0' && b == '9');
        }
        return up || down;
    }

    private static int CountDistinct(ReadOnlySpan<char> text)
    {
        var count = 0;
        for (var i = 0; i < text.Length; i++)
            if (!text[..i].Contains(text[i]))
                count++;
        return count;
    }

    private static char Plain(char c) => c switch
    {
        '0' => 'o', '1' => 'i', '3' => 'e', '4' => 'a', '5' => 's', '7' => 't', '@' => 'a', '$' => 's', '!' => 'i', _ => c,
    };
}
