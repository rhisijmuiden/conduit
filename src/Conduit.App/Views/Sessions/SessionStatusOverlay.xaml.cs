using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Conduit.App.Views.Sessions;

/// <summary>Connecting / ended / failed panel shown over a session host. Texts are passed in already localized.</summary>
public partial class SessionStatusOverlay : UserControl
{
    public SessionStatusOverlay()
    {
        InitializeComponent();
    }

    public event EventHandler? ReconnectRequested;

    public void SetIcon(string iconKey) => ProtocolIcon.Data = (Geometry)FindResource(iconKey);

    public void Show(string headline, string detail, string? error, bool busy, bool canReconnect)
    {
        Headline.Text = headline;
        Detail.Text = detail;
        ErrorText.Text = error ?? string.Empty;
        ErrorText.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ReconnectButton.Visibility = canReconnect ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Reconnect_Click(object sender, RoutedEventArgs e) => ReconnectRequested?.Invoke(this, EventArgs.Empty);
}
