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
            if (e.OldValue is MainViewModel old)
            {
                old.Unlock.PropertyChanged -= OnUnlockChanged;
                old.Unlock.Connect.PropertyChanged -= OnConnectChanged;
            }
            if (e.NewValue is MainViewModel vm)
            {
                vm.Unlock.PropertyChanged += OnUnlockChanged;
                vm.Unlock.Connect.PropertyChanged += OnConnectChanged;
            }
        };
    }

    private UnlockViewModel? Vm => (DataContext as MainViewModel)?.Unlock;

    private void OnUnlockChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UnlockViewModel.Mode)) FocusFirstField();
    }

    /// <summary>The next step has other controls, and a button that was disabled while busy has lost the focus.</summary>
    private void OnConnectChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Vm is not { IsConnectMode: true, Connect: var connect }) return;
        if (e.PropertyName == nameof(ConnectServerViewModel.Step) ||
            (e.PropertyName == nameof(ConnectServerViewModel.IsBusy) && !connect.IsBusy))
            FocusFirstField();
    }

    private void AddressInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (Vm?.Connect.CheckCommand is { } check && check.CanExecute(null)) check.Execute(null);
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
            case UnlockMode.Connect when Vm.Connect.IsSignInStep: SignInButton.Focus(); break;
            case UnlockMode.Connect: AddressInput.Focus(); break;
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
