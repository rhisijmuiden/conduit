using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows.Data;
using System.Windows.Markup;

namespace Conduit.App.Localization;

/// <summary>
/// Runtime-switchable string source. XAML binds through <see cref="LocExtension"/> (indexer binding),
/// so changing <see cref="Culture"/> updates every visible string without a restart.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static readonly string[] SupportedLanguages = ["en", "nl"];

    private static readonly ResourceManager Resources =
        new("Conduit.App.Resources.Strings", typeof(Loc).Assembly);

    public static Loc Instance { get; } = new();

    private CultureInfo _culture = CultureInfo.GetCultureInfo("en");

    private Loc() { }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed; view models refresh computed text here.</summary>
    public static event EventHandler? LanguageChanged;

    public CultureInfo Culture => _culture;

    /// <summary>Two-letter code of the current language ("en" or "nl").</summary>
    public string Language => _culture.TwoLetterISOLanguageName;

    public string this[string key] => Get(key);

    public void SetLanguage(string language)
    {
        if (!SupportedLanguages.Contains(language)) language = "en";
        if (language == Language) return;
        _culture = CultureInfo.GetCultureInfo(language);
        CultureInfo.CurrentUICulture = _culture;
        CultureInfo.DefaultThreadCurrentUICulture = _culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public static string Get(string key) =>
        Resources.GetString(key, Instance._culture) ?? $"[{key}]";

    public static string Format(string key, params object?[] args) =>
        string.Format(Instance._culture, Get(key), args);
}

/// <summary>Usage: <c>Text="{l:Loc Menu_File}"</c>.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }

    public LocExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
