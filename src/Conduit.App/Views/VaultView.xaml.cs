using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Conduit.App.ViewModels;

namespace Conduit.App.Views;

/// <summary>
/// Vault page. PasswordBox values are synced by hand (PasswordBox.Password is not bindable on purpose):
/// the box is filled when a credential is selected and written back on every change.
/// </summary>
public partial class VaultView : UserControl
{
    private bool _syncing;
    private VaultViewModel? _vm;

    public VaultView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnVmChanged;
            _vm = e.NewValue as VaultViewModel;
            if (_vm is not null) _vm.PropertyChanged += OnVmChanged;
            SyncBoxes();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) ClearBoxes();
            else SyncBoxes();
        };
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VaultViewModel.Selected)) SyncBoxes();
    }

    private void SyncBoxes()
    {
        _syncing = true;
        try
        {
            var item = _vm?.Selected;
            PasswordInput.Password = item?.Password ?? string.Empty;
            PassphraseInput.Password = item?.Passphrase ?? string.Empty;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ClearBoxes()
    {
        _syncing = true;
        PasswordInput.Clear();
        PassphraseInput.Clear();
        if (_vm?.Selected is { } item)
        {
            item.IsPasswordRevealed = false;
            item.IsKeyRevealed = false;
        }
        _syncing = false;
    }

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_syncing && _vm?.Selected is { } item) item.Password = PasswordInput.Password;
    }

    private void PassphraseInput_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_syncing && _vm?.Selected is { } item) item.Passphrase = PassphraseInput.Password;
    }

    private void Reveal_Toggled(object sender, RoutedEventArgs e) => SyncBoxes();
}
