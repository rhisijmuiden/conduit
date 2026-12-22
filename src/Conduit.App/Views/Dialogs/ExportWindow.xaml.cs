using System.Windows;
using Conduit.App.ViewModels;

namespace Conduit.App.Views.Dialogs;

public partial class ExportWindow : DialogWindow
{
    private readonly ExportViewModel _vm;

    public ExportWindow(ExportViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Closed += (_, _) =>
        {
            PasswordInput.Clear();
            ConfirmInput.Clear();
        };
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (await _vm.ExportAsync(PasswordInput.SecurePassword, ConfirmInput.SecurePassword))
            DialogResult = true;
        else if (_vm.ErrorText is not null)
            PasswordInput.Focus();
    }
}
