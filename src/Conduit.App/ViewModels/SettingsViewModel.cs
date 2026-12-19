using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Updates;

namespace Conduit.App.ViewModels;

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

    public string SettingsFilePath => _settings.FilePath;

    public void Refresh()
    {
        _refreshing = true;
        Theme = ThemeService.Current;
        Language = Loc.Instance.Language;
        Channel = _settings.Current.Channel;
        ReopenLastFile = _settings.Current.ReopenLastFile;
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

    private void Persist()
    {
        _settings.Save();
        _changed();
    }
}
