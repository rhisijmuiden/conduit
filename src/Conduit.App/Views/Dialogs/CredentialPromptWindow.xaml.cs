using System.Windows;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Model;

namespace Conduit.App.Views.Dialogs;

/// <summary>Connect-time credential prompt. Pre-fills username/domain from the (possibly empty) vault slot.</summary>
public partial class CredentialPromptWindow : DialogWindow
{
    private readonly Credential? _prefill;

    public CredentialPromptWindow(string title, string message, Credential? prefill, bool canSaveToVault, bool askDomain = true)
    {
        InitializeComponent();
        _prefill = prefill;
        Title = title;
        MessageText.Text = message;
        UsernameInput.Text = prefill?.Username ?? string.Empty;
        DomainInput.Text = prefill?.Domain ?? string.Empty;
        if (!askDomain) DomainPanel.Visibility = Visibility.Collapsed;   // SSH has no domain
        if (canSaveToVault && prefill is not null)
        {
            SaveCheck.Content = Loc.Format("Prompt_SaveToVault", prefill.Name);
            SaveCheck.Visibility = Visibility.Visible;
            SaveCheck.IsChecked = true;
        }
        Loaded += (_, _) =>
        {
            if (UsernameInput.Text.Length == 0) UsernameInput.Focus();
            else PasswordInput.Focus();
        };
        Closed += (_, _) => PasswordInput.Clear();
    }

    public CredentialPromptResult? Result { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (UsernameInput.Text.Trim().Length == 0)
        {
            UsernameInput.Focus();
            return;
        }

        // The Core model stores passwords as strings, so this is where the managed copy is made.
        var credential = new Credential
        {
            Id = Guid.NewGuid(),
            Name = _prefill?.Name ?? string.Empty,
            Username = UsernameInput.Text.Trim(),
            Domain = DomainInput.Text.Trim().Length == 0 ? null : DomainInput.Text.Trim(),
            Password = PasswordInput.Password.Length == 0 ? null : PasswordInput.Password,
        };
        Result = new CredentialPromptResult(credential, SaveCheck.IsChecked == true && SaveCheck.Visibility == Visibility.Visible);
        DialogResult = true;
    }
}
