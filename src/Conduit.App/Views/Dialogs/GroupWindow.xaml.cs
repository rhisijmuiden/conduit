using System.Windows;
using Conduit.App.ViewModels;

namespace Conduit.App.Views.Dialogs;

public partial class GroupWindow : DialogWindow
{
    private readonly GroupEditViewModel _vm;

    public GroupWindow(GroupEditViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            NameInput.Focus();
            NameInput.SelectAll();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Apply()) DialogResult = true;
        else NameInput.Focus();
    }
}
