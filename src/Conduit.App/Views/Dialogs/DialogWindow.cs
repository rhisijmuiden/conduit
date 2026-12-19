using System.Windows;
using System.Windows.Input;

namespace Conduit.App.Views.Dialogs;

/// <summary>Base for all dialogs: Conduit chrome (DialogWindowStyle), Esc closes, close button wired.</summary>
public class DialogWindow : Window
{
    public DialogWindow()
    {
        SetResourceReference(StyleProperty, "DialogWindowStyle");
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; // CLR property, cannot live in the style
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => Close()));
        // Bubbling KeyDown: an open ComboBox or popup gets Esc first.
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled)
            {
                e.Handled = true;
                Close();
            }
        };
    }
}
