using System.Windows;
using Conduit.App.ViewModels;

namespace Conduit.App.Views.Dialogs;

/// <summary>Shows where a filled-in account goes, once, before it is used. Enter does not accept.</summary>
public partial class AccountCheckWindow : DialogWindow
{
    public AccountCheckWindow(AccountCheckViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) => CancelButton.Focus();
    }

    private void Use_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
