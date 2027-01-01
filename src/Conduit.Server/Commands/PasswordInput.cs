namespace Conduit.Server.Commands;

/// <summary>Reads a password without showing it, or the first line of the input when that is redirected.</summary>
internal static class PasswordInput
{
    private const int MaxLength = 1024;

    /// <returns>The caller wipes the array.</returns>
    public static char[] Read()
    {
        if (Console.IsInputRedirected)
            return ReadLine(Console.In);

        Console.Error.Write("Master password of the file: ");
        var buffer = new char[MaxLength];
        var length = 0;
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        {
            if (key.Key == ConsoleKey.Backspace) length = Math.Max(0, length - 1);
            else if (!char.IsControl(key.KeyChar) && length < MaxLength) buffer[length++] = key.KeyChar;
        }
        Console.Error.WriteLine();
        return Take(buffer, length);
    }

    internal static char[] ReadLine(TextReader input)
    {
        var buffer = new char[MaxLength];
        var length = 0;
        while (length < MaxLength && input.Read() is var c and not -1 && c != '\n')
            buffer[length++] = (char)c;
        if (length > 0 && buffer[length - 1] == '\r')
            length--;
        return Take(buffer, length);
    }

    private static char[] Take(char[] buffer, int length)
    {
        var result = buffer[..length];
        Array.Clear(buffer);
        return result;
    }
}
