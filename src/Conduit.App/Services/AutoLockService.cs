using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Conduit.App.Services;

/// <summary>
/// Locks the open file when Windows locks (also: switching user, a dropped remote session, sleep) and after a time
/// without keyboard or mouse input. Input is measured for the whole Windows session, because input in an RDP or
/// terminal window never reaches WPF. When locking fails (the file cannot be saved) it tries again until the user is
/// back, and then says so.
/// </summary>
public sealed class AutoLockService : IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

    private readonly AppSettingsService _settings;
    private readonly Func<Task<bool>> _lock;
    private readonly Action _onFailed;
    private readonly Func<TimeSpan> _idleTime;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private DispatcherTimer? _timer;
    private bool _windowsLocked;
    private bool _pending;
    private bool _running;

    /// <param name="lockFile">Locks; false = not possible now, try again. True when there is nothing to lock.</param>
    /// <param name="onFailed">The user is back and the file is still open.</param>
    public AutoLockService(AppSettingsService settings, Func<Task<bool>> lockFile, Action onFailed, Func<TimeSpan>? idleTime = null)
    {
        _settings = settings;
        _lock = lockFile;
        _onFailed = onFailed;
        _idleTime = idleTime ?? SystemIdleTime;
    }

    public void Start()
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = CheckInterval };
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    /// <summary>SystemEvents are static: without this they keep the app objects alive.</summary>
    public void Dispose()
    {
        _timer?.Stop();
        _timer = null;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e) =>
        _dispatcher.InvokeAsync(() => OnSessionSwitchAsync(e.Reason));

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) _dispatcher.InvokeAsync(RequestLockAsync);
    }

    internal async Task OnSessionSwitchAsync(SessionSwitchReason reason)
    {
        switch (reason)
        {
            case SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect:
                _windowsLocked = true;
                await RequestLockAsync();
                break;
            case SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect:
                _windowsLocked = false;
                break;
        }
    }

    private async Task RequestLockAsync()
    {
        if (!_settings.Current.LockWithWindows) return;
        _pending = true;
        await TryLockAsync();
    }

    internal async Task CheckAsync()
    {
        var minutes = _settings.Current.LockAfterIdleMinutes;
        if (minutes > 0 && _idleTime() >= TimeSpan.FromMinutes(minutes))
        {
            _pending = true;
        }
        else if (_pending && !_windowsLocked && !_running)
        {
            // Someone is working again: do not lock under their hands, but tell them it did not happen.
            _pending = false;
            _onFailed();
            return;
        }
        if (_pending) await TryLockAsync();
    }

    private async Task TryLockAsync()
    {
        if (_running) return;   // still pending: the next check tries again
        _running = true;
        try
        {
            if (await _lock()) _pending = false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Still pending: tried again, and reported when the user is back.
        }
        finally
        {
            _running = false;
        }
    }

    private static TimeSpan SystemIdleTime()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        // Both are 32-bit tick counts that wrap after 49 days; the unchecked difference stays right.
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);
}
