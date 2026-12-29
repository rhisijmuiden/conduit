using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Updates;

namespace Conduit.App.ViewModels;

/// <summary>Info and updates dialog: version, channel switch, check and install updates.</summary>
public sealed partial class InfoViewModel : ObservableObject
{
    private readonly IUpdateService _updates;
    private readonly AppSettingsService _settings;
    private CancellationTokenSource? _cts;

    public InfoViewModel(IUpdateService updates, AppSettingsService settings)
    {
        _updates = updates;
        _settings = settings;
        _initializing = true;
        Channel = updates.Channel;
        StatusText = IdleStatus();
        _initializing = false;
    }

    private readonly bool _initializing;

    public string CurrentVersion => _updates.CurrentVersion;

    [ObservableProperty]
    private UpdateChannel _channel;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    [NotifyCanExecuteChangedFor(nameof(UpdateNowCommand))]
    private UpdateInfo? _available;

    public bool HasUpdate => Available is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(UpdateNowCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isDownloading;

    [ObservableProperty]
    private int _progress;

    partial void OnChannelChanged(UpdateChannel value)
    {
        if (_initializing) return;
        _updates.Channel = value;
        _settings.Current.Channel = value;
        _settings.Save();
        Available = null;
        StatusText = IdleStatus();
    }

    private bool CanCheck() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        IsBusy = true;
        StatusText = Loc.Get("Info_StatusChecking");
        _cts = new CancellationTokenSource();
        try
        {
            Available = await _updates.CheckAsync(_cts.Token);
            StatusText = Available is null
                ? (IsInstalled ? Loc.Get("Info_StatusUpToDate") : Loc.Get("Info_StatusNotInstalled"))
                : Loc.Format("Info_StatusAvailable", Available.Version);
        }
        catch (OperationCanceledException)
        {
            StatusText = Loc.Get("Info_StatusNotChecked");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText = IsUnavailable(ex) ? Loc.Get("Info_StatusUnavailable") : Loc.Format("Info_StatusFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanUpdate() => !IsBusy && Available is not null;

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateNowAsync()
    {
        if (Available is null) return;
        IsBusy = true;
        IsDownloading = true;
        StatusText = Loc.Get("Info_StatusDownloading");
        _cts = new CancellationTokenSource();
        try
        {
            await _updates.DownloadAndRestartAsync(Available, new Progress<int>(p => Progress = p), _cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = Loc.Get("Info_StatusNotChecked");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText = IsUnavailable(ex) ? Loc.Get("Info_StatusUnavailable") : Loc.Format("Info_StatusFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
            IsDownloading = false;
        }
    }

    public void Cancel() => _cts?.Cancel();

    /// <summary>False in a dev run / without the installer: updates cannot be applied.</summary>
    private bool IsInstalled => _updates is not IUpdateInstallState { IsInstalled: false };

    private string IdleStatus() => IsInstalled ? Loc.Get("Info_StatusNotChecked") : Loc.Get("Info_StatusNotInstalled");

    /// <summary>GitHub answers 403 or 429 when the anonymous rate limit is reached, 404 when the releases are missing.</summary>
    private static bool IsUnavailable(Exception ex) =>
        ex is System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests };
}
