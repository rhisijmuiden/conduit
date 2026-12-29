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
            if (!AnyOpen()) return;
            foreach (var dialog in WpfDialogs()) dialog.Close();
            foreach (var hwnd in NativeDialogs()) PostMessage(hwnd, WmClose, 0, 0);
            // Lets the modal loops end and the callers of ShowDialog run on.
            await Dispatcher.Yield(DispatcherPriority.Background);
            await Task.Delay(100);
        }
    }

    public static bool AnyOpen() => WpfDialogs().Count > 0 || NativeDialogs().Count > 0;

    /// <summary>Newest first: a dialog on top of another one belongs to it.</summary>
    private static List<DialogWindow> WpfDialogs() =>
        Application.Current?.Windows.OfType<DialogWindow>().Where(w => w.IsVisible).Reverse().ToList() ?? [];

    /// <summary>File pickers and other Windows dialogs on the UI thread. WM_CLOSE is their Cancel.</summary>
    private static List<nint> NativeDialogs()
    {
        var found = new List<nint>();
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
        {
            var name = new char[16];
            var length = GetClassName(hwnd, name, name.Length);
            if (IsWindowVisible(hwnd) && name.AsSpan(0, length).SequenceEqual(NativeDialogClass)) found.Add(hwnd);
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
