using System.Windows;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.Views.Dialogs;
using Conduit.Core.Model;

namespace Conduit.App.Views.Sessions;

public enum HostKeyDecision { Cancel, ConnectOnce, Trust }

/// <summary>
/// Asks whether to trust an SSH host key: first connect (unknown key) or, louder, when the key changed.
/// On a changed key the safe choice (Cancel) has the focus and Enter does not accept.
/// </summary>
public partial class HostKeyPromptWindow : DialogWindow
{
    public HostKeyPromptWindow(string hostAndPort, string keyType, string fingerprint, KnownHost? stored, bool vouched = false)
    {
        InitializeComponent();
        var mismatch = stored is not null;
        var otherType = stored is not null && stored.KeyType != keyType;
        Title = Loc.Get(mismatch ? "HostKey_MismatchTitle" : "HostKey_UnknownTitle");
        MessageText.Text = Loc.Format(otherType ? "HostKey_OtherTypeMessage" : mismatch ? "HostKey_MismatchMessage" : vouched ? "HostKey_VouchedMessage" : "HostKey_UnknownMessage", DisplayText.Clean(hostAndPort, 500));
        HostText.Text = DisplayText.Clean(hostAndPort, 500);
        KeyTypeText.Text = DisplayText.Clean(keyType);
        FingerprintText.Text = "SHA256:" + fingerprint;

        if (stored is not null)
        {
            MismatchPill.Visibility = Visibility.Visible;
            StoredLabel.Visibility = Visibility.Visible;
            StoredText.Visibility = Visibility.Visible;
            StoredText.Text = $"{DisplayText.Clean(stored.KeyType)}\nSHA256:{stored.Fingerprint}";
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
