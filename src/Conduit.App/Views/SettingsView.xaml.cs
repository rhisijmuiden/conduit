using System.Windows;
using System.Windows.Controls;
using Conduit.App.ViewModels;

namespace Conduit.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void SaveToken_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm || UpdateTokenBox.Password.Length == 0) return;
        vm.SetUpdateToken(UpdateTokenBox.Password);
        UpdateTokenBox.Clear();
    }

    private void RemoveToken_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm) vm.SetUpdateToken(null);
        UpdateTokenBox.Clear();
    }
}
