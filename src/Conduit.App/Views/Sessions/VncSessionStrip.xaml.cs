using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Conduit.App.Localization;
using Conduit.Core.Vnc;

namespace Conduit.App.Views.Sessions;

/// <summary>
/// Slim bar above a VNC screen: how well the session is protected, and the switches for this session. Sits above the
/// screen, not on it: WebView2 is always drawn on top of WPF.
/// </summary>
public partial class VncSessionStrip : UserControl
{
    private bool _connected;

    public VncSessionStrip()
    {
        InitializeComponent();
        SetProtection(VncProtection.None, signInOnly: false);
        UpdateButtons();
    }

    public event EventHandler? ViewOnlyChanged;

    public event EventHandler? FitToWindowChanged;

    public event EventHandler? CtrlAltDelRequested;

    public bool ViewOnly
    {
        get => ViewOnlyToggle.IsChecked == true;
        set => ViewOnlyToggle.IsChecked = value;
    }

    public bool FitToWindow
    {
        get => FitToggle.IsChecked == true;
        set => FitToggle.IsChecked = value;
    }

    /// <summary>Ctrl+Alt+Del only does something on a running session.</summary>
    public bool Connected
    {
        get => _connected;
        set
        {
            _connected = value;
            UpdateButtons();
        }
    }

    /// <param name="signInOnly">The sign-in was encrypted, but the session itself is not (RA2ne).</param>
    public void SetProtection(VncProtection protection, bool signInOnly)
    {
        var (text, explanation, icon, foreground, background) = protection switch
        {
            VncProtection.EncryptedVerified =>
                ("Vnc_Encrypted", "Vnc_EncryptedTooltip", "Icon.Lock", "SuccessBrush", "AccentTintBrush"),
            VncProtection.EncryptedUnverified =>
                ("Vnc_Unverified", "Vnc_UnverifiedTooltip", "Icon.ShieldAlert", "WarningBrush", "WarningTintBrush"),
            _ => ("Vnc_NotEncrypted", signInOnly ? "Vnc_SignInOnlyTooltip" : "Vnc_NotEncryptedTooltip",
                "Icon.LockOpen", "DangerBrush", "DangerTintBrush"),
        };
        Bind(Pill, ContentControl.ContentProperty, text);
        Bind(Pill, AutomationProperties.NameProperty, text);
        Bind(Pill, AutomationProperties.HelpTextProperty, explanation);
        Bind(PillExplanation, TextBlock.TextProperty, explanation);
        Pill.Tag = (Geometry)FindResource(icon);
        Pill.SetResourceReference(ForegroundProperty, foreground);
        Pill.SetResourceReference(BackgroundProperty, background);
    }

    /// <summary>Same as {l:Loc key} in XAML: follows a language switch.</summary>
    private static void Bind(FrameworkElement element, DependencyProperty property, string key) =>
        element.SetBinding(property, new Binding($"[{key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay });

    private void UpdateButtons() => CtrlAltDelButton.IsEnabled = _connected && !ViewOnly;

    // Checked/Unchecked and not Click: a toggle through UI Automation (screen reader) does not raise Click.
    private void ViewOnly_Changed(object sender, RoutedEventArgs e)
    {
        UpdateButtons();
        ViewOnlyChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Fit_Changed(object sender, RoutedEventArgs e) => FitToWindowChanged?.Invoke(this, EventArgs.Empty);

    private void CtrlAltDel_Click(object sender, RoutedEventArgs e) => CtrlAltDelRequested?.Invoke(this, EventArgs.Empty);
}
