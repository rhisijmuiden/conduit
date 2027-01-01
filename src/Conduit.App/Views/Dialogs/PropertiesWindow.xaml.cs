using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
        if (vm.IsReadOnly) MakeReadOnly(SectionContent);
        Loaded += (_, _) =>
        {
            if (vm.IsReadOnly)
            {
                CloseButton.Focus();
                return;
            }
            NameInput.Focus();
            NameInput.SelectAll();
        };
        Closed += (_, _) => CustomPassword.Clear();
    }

    /// <summary>
    /// Everything stays readable at full contrast and texts can be copied, which IsEnabled=False would take away.
    /// </summary>
    private static void MakeReadOnly(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            switch (child)
            {
                case TextBox box:
                    box.IsReadOnly = true;
                    break;
                case ToggleButton or ComboBox or PasswordBox:
                    ((Control)child).IsHitTestVisible = false;
                    ((Control)child).Focusable = false;
                    break;
                default:
                    MakeReadOnly(child);
                    break;
            }
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        _vm.SetCustomPassword(CustomPassword.Password);
        if (_vm.Apply()) DialogResult = true;
    }
}
