using System.Windows;
using Conduit.App.Localization;
using Conduit.App.Views.Dialogs;

namespace Conduit.App.Views.Sessions;

public enum HostKeyDecision { Cancel, ConnectOnce, Trust }

/// <summary>
/// Asks whether to trust an SSH host key: first connect (unknown key) or, louder, when the key changed.
/// On a changed key the safe choice (Cancel) has the focus and Enter does not accept.
/// </summary>
public partial class HostKeyPromptWindow : DialogWindow
{
    public HostKeyPromptWindow(string hostAndPort, string keyType, string fingerprint, string? storedFingerprint)
    {
        InitializeComponent();
        var mismatch = storedFingerprint is not null;
        Title = Loc.Get(mismatch ? "HostKey_MismatchTitle" : "HostKey_UnknownTitle");
        MessageText.Text = Loc.Format(mismatch ? "HostKey_MismatchMessage" : "HostKey_UnknownMessage", hostAndPort);
        HostText.Text = hostAndPort;
        KeyTypeText.Text = keyType;
        FingerprintText.Text = "SHA256:" + fingerprint;

        if (mismatch)
        {
            MismatchPill.Visibility = Visibility.Visible;
            StoredLabel.Visibility = Visibility.Visible;
            StoredText.Visibility = Visibility.Visible;
            StoredText.Text = "SHA256:" + storedFingerprint;
            TrustButton.Content = Loc.Get("HostKey_Replace");
            TrustButton.SetResourceReference(StyleProperty, "DangerButton");
            TrustButton.IsDefault = false;
            OnceButton.Visibility = Visibility.Collapsed;
        }
        Loaded += (_, _) => (mismatch ? CancelButton : TrustButton).Focus();
    }

    public HostKeyDecision Decision { get; private set; } = HostKeyDecision.Cancel;

    private void Once_Click(object sender, RoutedEventArgs e)
    {
        Decision = HostKeyDecision.ConnectOnce;
        DialogResult = true;
    }

    private void Trust_Click(object sender, RoutedEventArgs e)
    {
        Decision = HostKeyDecision.Trust;
        DialogResult = true;
    }
}
