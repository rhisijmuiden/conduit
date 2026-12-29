using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Conduit.App.ViewModels;

namespace Conduit.App.Views;

/// <summary>Start and lock screen. Passwords go straight from the PasswordBox (SecureString) to the view model.</summary>
public partial class UnlockView : UserControl
{
    public UnlockView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.Unlock.PropertyChanged -= OnUnlockChanged;
            if (e.NewValue is MainViewModel vm) vm.Unlock.PropertyChanged += OnUnlockChanged;
        };
    }

    private UnlockViewModel? Vm => (DataContext as MainViewModel)?.Unlock;

    private void OnUnlockChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UnlockViewModel.Mode)) FocusFirstField();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible) FocusFirstField();
        else ClearPasswords();
    }

    private void FocusFirstField()
    {
        Dispatcher.InvokeAsync(() =>
        {
            ClearPasswords();
            FocusInput();
        }, DispatcherPriority.Input);
    }

    /// <summary>
    /// The window became active while locked. Windows gives the keyboard back to the control that had it before, which
    /// can be a hidden session: the password must be typed here, not there.
    /// </summary>
    public void TakeFocus() => Dispatcher.InvokeAsync(() =>
    {
        if (IsVisible && !IsKeyboardFocusWithin) FocusInput();
    }, DispatcherPriority.Input);

    private void FocusInput()
    {
        switch (Vm?.Mode)
        {
            case UnlockMode.Open: OpenPassword.Focus(); break;
            case UnlockMode.Create: CreatePassword.Focus(); break;
            default: CreateButton.Focus(); break;
        }
    }

    private void ClearPasswords()
    {
        OpenPassword.Clear();
        CreatePassword.Clear();
        CreateConfirm.Clear();
    }

    private async void UnlockButton_Click(object sender, RoutedEventArgs e) => await UnlockAsync();

    private async void OpenPassword_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await UnlockAsync();
    }

    private async Task UnlockAsync()
    {
        if (Vm is not { } vm) return;
        await vm.UnlockAsync(OpenPassword.SecurePassword);
        OpenPassword.Clear();
        if (vm.ErrorText is not null) OpenPassword.Focus();
    }

    private async void CreateButton_Click(object sender, RoutedEventArgs e) => await CreateAsync();

    private async void CreatePassword_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (ReferenceEquals(sender, CreatePassword)) CreateConfirm.Focus();
        else await CreateAsync();
    }

    private async Task CreateAsync()
    {
        if (Vm is not { } vm) return;
        await vm.CreateAsync(CreatePassword.SecurePassword, CreateConfirm.SecurePassword);
        if (vm.ErrorText is not null)
        {
            CreateConfirm.Clear();
            CreatePassword.Focus();
        }
    }
}
