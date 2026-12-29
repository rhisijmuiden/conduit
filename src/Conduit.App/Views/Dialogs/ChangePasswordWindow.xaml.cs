using System.Windows;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.Core.Storage;

namespace Conduit.App.Views.Dialogs;

public partial class ChangePasswordWindow : DialogWindow
{
    public ChangePasswordWindow()
    {
        InitializeComponent();
        Closed += (_, _) =>
        {
            CurrentInput.Clear();
            NewInput.Clear();
            ConfirmInput.Clear();
        };
    }

    /// <summary>Both owned by the caller, who must clear them.</summary>
    public char[]? Current { get; private set; }

    public char[]? New { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string? error = null;
        if (CurrentInput.SecurePassword.Length == 0) error = Loc.Get("Unlock_ErrorEmpty");
        else if (NewInput.SecurePassword.Length < UnlockViewModel.MinPasswordLength)
            error = Loc.Format("Unlock_ErrorTooShort", UnlockViewModel.MinPasswordLength);

        if (error is null)
        {
            var next = SecretText.ToChars(NewInput.SecurePassword);
            var confirm = SecretText.ToChars(ConfirmInput.SecurePassword);
            var same = SecretText.Equal(next, confirm);
            SecretText.Clear(confirm);
            var common = PasswordPolicy.IsTooCommon(next);
            if (same && !common)
            {
                Current = SecretText.ToChars(CurrentInput.SecurePassword);
                New = next;
                DialogResult = true;
                return;
            }
            SecretText.Clear(next);
            error = Loc.Get(common ? "Unlock_ErrorCommon" : "Unlock_ErrorMismatch");
        }

        ErrorText.Text = error;
        ErrorText.Visibility = Visibility.Visible;
    }
}
