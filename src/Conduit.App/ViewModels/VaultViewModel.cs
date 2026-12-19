using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Model;

namespace Conduit.App.ViewModels;

/// <summary>Credential vault page: list of named credentials (slots) and an editor for the selected one.</summary>
public sealed partial class VaultViewModel : ObservableObject
{
    private readonly ConnectionDocument _doc;
    private readonly DialogService _dialogs;
    private readonly Action _markDirty;

    public VaultViewModel(ConnectionDocument doc, DialogService dialogs, Action markDirty)
    {
        _doc = doc;
        _dialogs = dialogs;
        _markDirty = markDirty;
        Reload();
        // Weak: the vault page lives only while the file is unlocked.
        System.Windows.WeakEventManager<Loc, EventArgs>.AddHandler(null!, nameof(Loc.LanguageChanged), OnLanguageChanged);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        foreach (var item in Items) item.RefreshText();
    }

    public ObservableCollection<CredentialItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    private CredentialItemViewModel? _selected;

    public bool HasSelection => Selected is not null;

    public bool IsEmpty => Items.Count == 0;

    public void Reload()
    {
        var selectedId = Selected?.Model.Id;
        Items.Clear();
        foreach (var c in _doc.Vault.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            Items.Add(new CredentialItemViewModel(c, CountUsage(c.Id), _markDirty));
        Selected = Items.FirstOrDefault(i => i.Model.Id == selectedId) ?? Items.FirstOrDefault();
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void Add()
    {
        var credential = new Credential { Name = Loc.Get("Vault_NewName") };
        _doc.Vault.Add(credential);
        var item = new CredentialItemViewModel(credential, 0, _markDirty);
        Items.Add(item);
        Selected = item;
        _markDirty();
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Delete()
    {
        if (Selected is not { } item) return;
        var message = item.UsageCount > 0
            ? Loc.Format("Vault_DeleteInUse", item.Name, item.UsageCount)
            : Loc.Format("Vault_DeleteMessage", item.Name);
        if (!_dialogs.Confirm(Loc.Get("Vault_DeleteTitle"), message, Loc.Get("Common_Delete"), danger: true)) return;

        item.Model.Password = null;
        item.Model.Passphrase = null;
        item.Model.PrivateKeyPem = null;
        _doc.Vault.Remove(item.Model);
        Items.Remove(item);
        Selected = Items.FirstOrDefault();
        _markDirty();
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Folders and hosts that point at this credential (connection or gateway).</summary>
    private int CountUsage(Guid id)
    {
        static bool Uses(CredentialRef r, Guid id) => r.Mode == CredentialMode.Vault && r.VaultId == id;
        var folders = _doc.EnumerateFolders().Prepend(_doc.Root)
            .Count(f => Uses(f.Credentials, id) || Uses(f.Gateway.Credentials, id));
        var hosts = _doc.EnumerateHosts()
            .Count(x => Uses(x.Host.Credentials, id) || Uses(x.Host.Gateway.Credentials, id));
        return folders + hosts;
    }
}

/// <summary>Edits one vault credential in place (the document is marked dirty on every change).</summary>
public sealed partial class CredentialItemViewModel : ObservableObject
{
    private readonly Action _markDirty;

    public CredentialItemViewModel(Credential model, int usageCount, Action markDirty)
    {
        Model = model;
        UsageCount = usageCount;
        _markDirty = markDirty;
    }

    public Credential Model { get; }

    public int UsageCount { get; }

    public void RefreshText() => OnPropertyChanged(nameof(UsageText));

    public string UsageText => UsageCount == 0 ? Loc.Get("Vault_NotUsed") : Loc.Format("Vault_UsedBy", UsageCount);

    /// <summary>Slot without a password or key: someone still has to fill it in.</summary>
    public bool NeedsSecret => !Model.HasSecret;

    public string Name
    {
        get => Model.Name;
        set { if (Model.Name != value) { Model.Name = value; Changed(); } }
    }

    public string? Username
    {
        get => Model.Username;
        set { if (Model.Username != value) { Model.Username = Normalize(value); Changed(); } }
    }

    public string? Domain
    {
        get => Model.Domain;
        set { if (Model.Domain != value) { Model.Domain = Normalize(value); Changed(); } }
    }

    /// <summary>Bound only while "show password" is on, otherwise set from the PasswordBox.</summary>
    public string? Password
    {
        get => Model.Password;
        set { if (Model.Password != value) { Model.Password = Normalize(value); Changed(); } }
    }

    public string? PrivateKeyPem
    {
        get => Model.PrivateKeyPem;
        set { if (Model.PrivateKeyPem != value) { Model.PrivateKeyPem = Normalize(value); Changed(); } }
    }

    public string? Passphrase
    {
        get => Model.Passphrase;
        set { if (Model.Passphrase != value) { Model.Passphrase = Normalize(value); Changed(); } }
    }

    public bool HasPrivateKey => Model.PrivateKeyPem is not null;

    [ObservableProperty]
    private bool _isPasswordRevealed;

    [ObservableProperty]
    private bool _isKeyRevealed;

    [RelayCommand]
    private void ClearPrivateKey()
    {
        PrivateKeyPem = null;
        Passphrase = null;
        OnPropertyChanged(nameof(PrivateKeyPem));
        OnPropertyChanged(nameof(Passphrase));
    }

    private static string? Normalize(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private void Changed([System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        OnPropertyChanged(property);
        OnPropertyChanged(nameof(NeedsSecret));
        OnPropertyChanged(nameof(HasPrivateKey));
        _markDirty();
    }
}
