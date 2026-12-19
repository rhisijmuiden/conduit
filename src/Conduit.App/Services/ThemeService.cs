using System.Windows;

namespace Conduit.App.Services;

/// <summary>
/// Swaps the colour dictionary (Themes/Dark.xaml or Themes/Light.xaml, generated from brand/tokens.json)
/// at runtime. All controls use DynamicResource, so the switch is instant.
/// </summary>
public static class ThemeService
{
    public const string Dark = "dark";
    public const string Light = "light";

    public static string Current { get; private set; } = Dark;

    public static event EventHandler? ThemeChanged;

    public static void Apply(string theme)
    {
        theme = theme == Light ? Light : Dark;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var uri = new Uri(theme == Light ? "Themes/Light.xaml" : "Themes/Dark.xaml", UriKind.Relative);
        var replacement = new ResourceDictionary { Source = uri };

        // Index 0 is reserved for the colour dictionary (see App.xaml).
        if (dictionaries.Count > 0) dictionaries[0] = replacement;
        else dictionaries.Add(replacement);

        Current = theme;
        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }
}
