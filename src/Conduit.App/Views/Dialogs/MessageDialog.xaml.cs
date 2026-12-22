using System.Windows;
using Conduit.App.Services;

namespace Conduit.App.Views.Dialogs;

/// <summary>Confirm / alert / save-changes dialog. All texts are passed in already localized.</summary>
public partial class MessageDialog : DialogWindow
{
    public MessageDialog(string title, string message, string primary, string? secondary, string? cancel, bool danger)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        PrimaryButton.Content = primary;
        if (danger) PrimaryButton.SetResourceReference(StyleProperty, "DangerButton");

        SecondaryButton.Content = secondary;
        SecondaryButton.Visibility = secondary is null ? Visibility.Collapsed : Visibility.Visible;
        CancelButton.Content = cancel;
        CancelButton.Visibility = cancel is null ? Visibility.Collapsed : Visibility.Visible;

        // Destructive actions start on Cancel so Enter does not delete by accident.
        Loaded += (_, _) => (danger && cancel is not null ? CancelButton : PrimaryButton).Focus();
        if (danger) PrimaryButton.IsDefault = false;
    }

    public DialogChoice Choice { get; private set; } = DialogChoice.Cancel;

    private void Primary_Click(object sender, RoutedEventArgs e)
    {
        Choice = DialogChoice.Primary;
        DialogResult = true;
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        Choice = DialogChoice.Secondary;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Choice = DialogChoice.Cancel;
        DialogResult = false;
    }
}
