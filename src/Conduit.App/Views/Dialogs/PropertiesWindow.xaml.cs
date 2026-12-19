using System.Windows;
using Conduit.App.ViewModels;

namespace Conduit.App.Views.Dialogs;

public partial class PropertiesWindow : DialogWindow
{
    private readonly PropertiesViewModel _vm;

    public PropertiesWindow(PropertiesViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            NameInput.Focus();
            NameInput.SelectAll();
        };
        Closed += (_, _) => CustomPassword.Clear();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        _vm.SetCustomPassword(CustomPassword.Password);
        if (_vm.Apply()) DialogResult = true;
    }
}
