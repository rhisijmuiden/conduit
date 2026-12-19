using System.Windows;
using Conduit.App.Services;

namespace Conduit.App.Views.Dialogs;

public partial class PasswordPromptWindow : DialogWindow
{
    public PasswordPromptWindow(string title, string message)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        Closed += (_, _) => Input.Clear();
    }

    /// <summary>Owned by the caller, who must clear it.</summary>
    public char[]? Password { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (Input.SecurePassword.Length == 0)
        {
            Input.Focus();
            return;
        }
        Password = SecretText.ToChars(Input.SecurePassword);
        DialogResult = true;
    }
}
