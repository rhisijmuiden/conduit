using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Updates;

namespace Conduit.App.ViewModels;

/// <summary>One choice for "lock after ... without activity". 0 minutes = never.</summary>
public sealed class IdleLockOption(int minutes) : ObservableObject
{
    public int Minutes { get; } = minutes;

    public string Text => Minutes == 0 ? Loc.Get("Settings_LockIdleNever") : Loc.Plural("Settings_LockIdleMinutes", Minutes);

    public void RefreshText() => OnPropertyChanged(nameof(Text));

    public override string ToString() => Text;   // read by screen readers
}

/// <summary>Settings page: theme, language, update channel, start behaviour. Changes apply immediately.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettingsService _settings;
    private readonly IUpdateService _updates;
    private readonly Action _changed;
    private bool _refreshing;

    public SettingsViewModel(AppSettingsService settings, IUpdateService updates, Action changed)
    {
        _settings = settings;
        _updates = updates;
        _changed = changed;
        var minutes = Math.Max(0, settings.Current.LockAfterIdleMinutes);
        IdleLockOptions = new[] { 5, 15, 30, 60, minutes }.Where(m => m > 0).Distinct().Order().Append(0)
            .Select(m => new IdleLockOption(m)).ToList();
        _idleLock = IdleLockOptions.First(o => o.Minutes == minutes);
        Refresh();
    }

    [ObservableProperty]
    private string _theme = ThemeService.Dark;

    [ObservableProperty]
    private string _language = "en";

    [ObservableProperty]
    private UpdateChannel _channel;

    [ObservableProperty]
    private bool _reopenLastFile;

    [ObservableProperty]
    private bool _lockWithWindows;

    [ObservableProperty]
    private IdleLockOption _idleLock;

    /// <summary>Also holds a value that was typed into settings.json by hand.</summary>
    public IReadOnlyList<IdleLockOption> IdleLockOptions { get; }

    public string SettingsFilePath => _settings.FilePath;

    /// <summary>True when a GitHub update token is stored (DPAPI) or set via the environment variable.</summary>
    public bool HasUpdateToken => UpdateToken.Read(_settings.Current) is not null;

    public string UpdateTokenStatus => UpdateToken.FromEnvironment
        ? Loc.Get("Settings_UpdateTokenFromEnv")
        : HasUpdateToken ? Loc.Get("Settings_UpdateTokenSaved") : Loc.Get("Settings_UpdateTokenNone");

    /// <summary>Stores the token DPAPI-protected for the current Windows user. Empty clears it.</summary>
    public void SetUpdateToken(string? token)
    {
        _settings.Current.UpdateTokenProtected = UpdateToken.Protect(token);
        Persist();
        OnPropertyChanged(nameof(HasUpdateToken));
        OnPropertyChanged(nameof(UpdateTokenStatus));
    }

    public void Refresh()
    {
        _refreshing = true;
        Theme = ThemeService.Current;
        Language = Loc.Instance.Language;
        Channel = _settings.Current.Channel;
        ReopenLastFile = _settings.Current.ReopenLastFile;
        LockWithWindows = _settings.Current.LockWithWindows;
        foreach (var option in IdleLockOptions) option.RefreshText();   // language
        OnPropertyChanged(nameof(HasUpdateToken));
        OnPropertyChanged(nameof(UpdateTokenStatus));
        _refreshing = false;
    }

    partial void OnThemeChanged(string value)
    {
        if (_refreshing || value == ThemeService.Current) return;
        ThemeService.Apply(value);
        _settings.Current.Theme = value;
        Persist();
    }

    partial void OnLanguageChanged(string value)
    {
        if (_refreshing || value == Loc.Instance.Language) return;
        Loc.Instance.SetLanguage(value);
        _settings.Current.Language = value;
        Persist();
    }

    partial void OnChannelChanged(UpdateChannel value)
    {
        if (_refreshing) return;
        _settings.Current.Channel = value;
        _updates.Channel = value;
        Persist();
    }

    partial void OnReopenLastFileChanged(bool value)
    {
        if (_refreshing) return;
        _settings.Current.ReopenLastFile = value;
        Persist();
    }

    partial void OnLockWithWindowsChanged(bool value)
    {
        if (_refreshing) return;
        _settings.Current.LockWithWindows = value;
        Persist();
    }

    partial void OnIdleLockChanged(IdleLockOption value)
    {
        if (_refreshing || value is null) return;
        _settings.Current.LockAfterIdleMinutes = value.Minutes;
        Persist();
    }

    private void Persist()
    {
        _settings.Save();
        _changed();
    }
}
