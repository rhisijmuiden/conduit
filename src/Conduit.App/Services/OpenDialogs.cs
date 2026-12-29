using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Conduit.App.Views.Dialogs;

namespace Conduit.App.Services;

/// <summary>Cancels every dialog of the app, so nothing stays readable or usable on top of the lock screen.</summary>
internal static class OpenDialogs
{
    private const uint WmClose = 0x0010;
    private const string NativeDialogClass = "#32770";

    /// <summary>
    /// Returns when the dialogs are gone and the code that opened them has handled the cancel (at most two seconds).
    /// </summary>
    public static async Task CancelAllAsync()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var closed = CloseWpfDialogs() + CloseNativeDialogs();
            // Lets the modal loops end and the callers of ShowDialog run on.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (closed == 0) return;
            await Task.Delay(100);
        }
    }

    /// <summary>A dialog of the app or of Windows is open on the UI thread.</summary>
    public static bool Any() =>
        (Application.Current?.Windows.OfType<DialogWindow>().Any(w => w.IsVisible) ?? false) || NativeDialogs().Count > 0;

    private static int CloseWpfDialogs()
    {
        var dialogs = Application.Current?.Windows.OfType<DialogWindow>().Where(w => w.IsVisible).ToList() ?? [];
        // Newest first: a dialog on top of another one belongs to it.
        for (var i = dialogs.Count - 1; i >= 0; i--) dialogs[i].Close();
        return dialogs.Count;
    }

    /// <summary>File pickers and other Windows dialogs on the UI thread. WM_CLOSE is their Cancel.</summary>
    private static int CloseNativeDialogs()
    {
        var count = 0;
        foreach (var hwnd in NativeDialogs())
            if (PostMessage(hwnd, WmClose, 0, 0)) count++;
        return count;
    }

    private static List<nint> NativeDialogs()
    {
        var found = new List<nint>();
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
        {
            var name = new char[16];
            var length = GetClassName(hwnd, name, name.Length);
            if (IsWindowVisible(hwnd) && name.AsSpan(0, length).SequenceEqual(NativeDialogClass))
                found.Add(hwnd);
            return true;
        }, 0);
        return found;
    }

    private delegate bool EnumWindowsCallback(nint hwnd, nint state);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowsCallback callback, nint state);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, [Out] char[] name, int maxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
