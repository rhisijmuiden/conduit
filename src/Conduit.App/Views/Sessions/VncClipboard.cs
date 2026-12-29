using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// Text clipboard of one VNC connection: remembers what was last exchanged, so what we sent does not come back as something new.
/// UI thread only.
/// </summary>
internal sealed class VncClipboard
{
    private string? _last;

    /// <summary>Text to send to the server, or null when there is none (or none that may leave this PC).</summary>
    public string? TakeLocal()
    {
        try
        {
            return Clipboard.GetDataObject() is { } data ? TakeFrom(data) : null;
        }
        catch (Exception ex) when (ex is COMException or ExternalException or OutOfMemoryException)
        {
            return null;   // another program holds the clipboard
        }
    }

    internal string? TakeFrom(IDataObject data)
    {
        if (IsPrivate(data) || data.GetData(DataFormats.UnicodeText) is not string { Length: > 0 and <= VncWebView.MaxClipboard } text) return null;
        text = Normalize(text);
        return _last = text;   // the server may send it back; that is not news
    }

    /// <summary>Puts text from the server on the Windows clipboard.</summary>
    public void PutLocal(string text)
    {
        text = Normalize(text);
        if (text.Length == 0 || text == _last) return;
        try
        {
            Clipboard.SetText(text.Replace("\n", "\r\n"));
            _last = text;
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            // Another program holds the clipboard; the next copy on the server tries again.
        }
    }

    /// <summary>Password managers mark what they copy with one of these formats so that nothing else keeps or forwards it.</summary>
    internal static bool IsPrivate(IDataObject data) =>
        data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") ||
        data.GetDataPresent("Clipboard Viewer Ignore") ||
        IsZero(data, "CanIncludeInClipboardHistory") || IsZero(data, "CanUploadToCloudClipboard");

    private static bool IsZero(IDataObject data, string format) => data.GetDataPresent(format) && !IsNonZero(data.GetData(format));

    /// <summary>A DWORD as WPF hands it over. Unreadable counts as 0: rather not sent than leaked.</summary>
    private static bool IsNonZero(object? value)
    {
        switch (value)
        {
            case int i: return i != 0;
            case byte[] b: return b.Any(x => x != 0);
            case Stream s:
                s.Position = 0;
                for (var x = s.ReadByte(); x >= 0; x = s.ReadByte())
                    if (x != 0) return true;
                return false;
            default: return false;
        }
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\0", string.Empty);
}
