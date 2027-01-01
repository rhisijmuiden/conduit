using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.Core.Model;
using Conduit.Core.Resolution;

namespace Conduit.App.ViewModels;

public sealed record PropertiesSection(string Key, string TitleKey, string IconKey)
{
    public string Title => Loc.Get(TitleKey);
}

public enum GatewayCredentialKind { Inherit, Ask, Vault }

public sealed record GatewayCredentialOption(GatewayCredentialKind Kind, Credential? Credential, string Label);

/// <summary>One row of the "What does each host inherit?" table.</summary>
public sealed record InheritRow(string Host, string Credential, string CredentialSource, string Gateway, string GatewaySource);

/// <summary>
/// Properties dialog for a folder or a host. Edits are kept in this view model and written to the
/// model only by <see cref="Apply"/> (OK). The inheritance table previews the unsaved edits.
/// </summary>
public sealed partial class PropertiesViewModel : ObservableObject
{
    private readonly ConnectionDocument _doc;
    private readonly Func<Guid, string?> _folderName;
    private readonly Folder? _folder;
    private readonly HostEntry? _host;
    private readonly bool _loading;
    private string? _newCustomPassword;

    public PropertiesViewModel(ConnectionDocument doc, object model, Func<Guid, string?> folderName, bool isNew, string? readOnlyText = null)
    {
        _doc = doc;
        _folderName = folderName;
        _folder = model as Folder;
        _host = model as HostEntry;
        IsNew = isNew;
        ReadOnlyText = readOnlyText;
        _loading = true;

        Sections.Add(new("General", "Props_SectionGeneral", "Icon.Info"));
        Sections.Add(new("Credentials", "Props_SectionCredentials", "Icon.Key"));
        if (IsHost)
        {
            Sections.Add(new("Display", "Props_SectionDisplay", "Icon.Display"));
            Sections.Add(new("Resources", "Props_SectionResources", "Icon.Plug"));
        }
        if (!IsReadOnly) Sections.Add(new("Access", "Props_SectionAccess", "Icon.Users"));
        SelectedSection = Sections[0];

        foreach (var c in doc.Vault.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            VaultOptions.Add(c);

        GatewayCredentialOptions.Add(new(GatewayCredentialKind.Inherit, null, Loc.Get("Props_GatewayCredInherit")));
        GatewayCredentialOptions.Add(new(GatewayCredentialKind.Ask, null, Loc.Get("Props_GatewayCredAsk")));
        foreach (var c in VaultOptions)
            GatewayCredentialOptions.Add(new(GatewayCredentialKind.Vault, c, c.Name));

        Load();
        _loading = false;
        RefreshInheritance();
    }

    // ---------------- identity ----------------

    public bool IsNew { get; }

    /// <summary>Why nothing can be changed here (the settings come from a server); null = editable.</summary>
    public string? ReadOnlyText { get; }

    public bool IsReadOnly => ReadOnlyText is not null;

    public bool IsHost => _host is not null;

    public bool IsFolder => _folder is not null;

    public string DialogTitle => IsHost
        ? Loc.Get(IsNew ? "Props_TitleNewHost" : "Props_TitleHost")
        : Loc.Get("Props_TitleFolder");

    public ObservableCollection<PropertiesSection> Sections { get; } = [];

    [ObservableProperty]
    private PropertiesSection? _selectedSection;

    [ObservableProperty]
    private string? _errorText;

    // ---------------- general ----------------

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _address = string.Empty;

    [ObservableProperty]
    private string _portText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRdp), nameof(IsSsh), nameof(IsVnc), nameof(DefaultPortHint), nameof(IsGatewayApplicable))]
    private Protocol _protocol = Protocol.Rdp;

    [ObservableProperty]
    private string _notes = string.Empty;

    public bool IsRdp => IsHost && Protocol == Protocol.Rdp;

    public bool IsSsh => IsHost && Protocol == Protocol.Ssh;

    public bool IsVnc => IsHost && Protocol == Protocol.Vnc;

    public string DefaultPortHint => Loc.Format("Props_PortDefault", ConnectionResolver.DefaultPort(Protocol));

    // ---------------- credentials ----------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVaultMode), nameof(IsCustomMode))]
    private CredentialMode _credentialMode;

    public bool IsVaultMode => CredentialMode == CredentialMode.Vault;

    public bool IsCustomMode => CredentialMode == CredentialMode.Custom;

    public ObservableCollection<Credential> VaultOptions { get; } = [];

    public bool HasVault => VaultOptions.Count > 0;

    [ObservableProperty]
    private Credential? _selectedVaultCredential;

    [ObservableProperty]
    private string _customUsername = string.Empty;

    [ObservableProperty]
    private string _customDomain = string.Empty;

    public bool HasStoredCustomPassword => _host?.Credentials.Inline?.Password is not null;

    /// <summary>Set by the view from its PasswordBox when the user typed a new password.</summary>
    public void SetCustomPassword(string? password) => _newCustomPassword = string.IsNullOrEmpty(password) ? null : password;

    // ---------------- gateway ----------------

    public bool IsGatewayApplicable => IsFolder || IsRdp;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGatewayOn))]
    private GatewayMode _gatewayMode;

    public bool IsGatewayOn => GatewayMode == GatewayMode.On;

    [ObservableProperty]
    private string _gatewayHost = string.Empty;

    [ObservableProperty]
    private string _gatewayPortText = "443";

    public ObservableCollection<GatewayCredentialOption> GatewayCredentialOptions { get; } = [];

    [ObservableProperty]
    private GatewayCredentialOption? _selectedGatewayCredential;

    [ObservableProperty]
    private bool _useConnectionCredentials;

    [ObservableProperty]
    private bool _bypassForLocal = true;

    // ---------------- display / resources (host) ----------------

    [ObservableProperty]
    private string _widthText = string.Empty;

    [ObservableProperty]
    private string _heightText = string.Empty;

    [ObservableProperty]
    private bool _fullScreen;

    [ObservableProperty]
    private bool _redirectClipboard = true;

    [ObservableProperty]
    private bool _redirectDrives;

    [ObservableProperty]
    private bool _redirectPrinters;

    [ObservableProperty]
    private bool _adminSession;

    [ObservableProperty]
    private string _terminalFont = string.Empty;

    [ObservableProperty]
    private string _fontSizeText = "13";

    [ObservableProperty]
    private bool _agentForwarding;

    [ObservableProperty]
    private bool _vncScaleToFit = true;

    [ObservableProperty]
    private bool _vncShareClipboard = true;

    [ObservableProperty]
    private bool _vncViewOnly;

    // ---------------- inheritance preview ----------------

    public ObservableCollection<InheritRow> InheritRows { get; } = [];

    [ObservableProperty]
    private string? _inheritMoreText;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading) return;
        switch (e.PropertyName)
        {
            case nameof(ErrorText):
            case nameof(SelectedSection):
            case nameof(InheritMoreText):
                return;
        }

        // After a failed OK, re-check on every edit so a fixed field clears its message right away.
        if (ErrorText is not null) ErrorText = Validate(out _);

        switch (e.PropertyName)
        {
            case nameof(Name):
            case nameof(CredentialMode):
            case nameof(SelectedVaultCredential):
            case nameof(CustomUsername):
            case nameof(GatewayMode):
            case nameof(GatewayHost):
            case nameof(GatewayPortText):
            case nameof(SelectedGatewayCredential):
            case nameof(UseConnectionCredentials):
            case nameof(Protocol):
                RefreshInheritance();
                break;
        }
    }

    // ---------------- load / apply ----------------

    private void Load()
    {
        var creds = _folder?.Credentials ?? _host!.Credentials;
        var gw = _folder?.Gateway ?? _host!.Gateway;

        Name = _folder?.Name ?? _host!.Name;
        Notes = (_folder?.Notes ?? _host?.Notes) ?? string.Empty;

        CredentialMode = IsFolder && creds.Mode == CredentialMode.Custom ? CredentialMode.Inherit : creds.Mode;
        SelectedVaultCredential = VaultOptions.FirstOrDefault(c => c.Id == creds.VaultId);
        CustomUsername = creds.Inline?.Username ?? string.Empty;
        CustomDomain = creds.Inline?.Domain ?? string.Empty;

        GatewayMode = gw.Mode;
        GatewayHost = gw.Host ?? string.Empty;
        GatewayPortText = gw.Port.ToString(Loc.Instance.Culture);
        UseConnectionCredentials = gw.UseConnectionCredentials;
        BypassForLocal = gw.BypassForLocal;
        SelectedGatewayCredential = gw.Credentials.Mode switch
        {
            CredentialMode.Vault => GatewayCredentialOptions.FirstOrDefault(o => o.Credential?.Id == gw.Credentials.VaultId)
                                    ?? GatewayCredentialOptions[0],
            CredentialMode.Ask => GatewayCredentialOptions[1],
            _ => GatewayCredentialOptions[0],
        };

        if (_host is { } h)
        {
            Address = h.Address;
            PortText = h.Port?.ToString(Loc.Instance.Culture) ?? string.Empty;
            Protocol = h.Protocol;
            WidthText = h.Rdp.Width?.ToString(Loc.Instance.Culture) ?? string.Empty;
            HeightText = h.Rdp.Height?.ToString(Loc.Instance.Culture) ?? string.Empty;
            FullScreen = h.Rdp.FullScreen;
            RedirectClipboard = h.Rdp.RedirectClipboard;
            RedirectDrives = h.Rdp.RedirectDrives;
            RedirectPrinters = h.Rdp.RedirectPrinters;
            AdminSession = h.Rdp.AdminSession;
            TerminalFont = h.Ssh.TerminalFont ?? string.Empty;
            FontSizeText = h.Ssh.FontSize.ToString(Loc.Instance.Culture);
            AgentForwarding = h.Ssh.AgentForwarding;
            VncScaleToFit = h.Vnc.ScaleToFit;
            VncShareClipboard = h.Vnc.ShareClipboard;
            VncViewOnly = h.Vnc.ViewOnly;
        }
    }

    /// <summary>Validates and writes to the model. False = stay in the dialog (see <see cref="ErrorText"/>).</summary>
    public bool Apply()
    {
        if (IsReadOnly) return false;
        ErrorText = Validate(out var section);
        if (ErrorText is not null)
        {
            SelectedSection = Sections.FirstOrDefault(s => s.Key == section) ?? SelectedSection;
            return false;
        }

        var name = Name.Trim();
        var creds = BuildCredentials();
        var gw = BuildGateway();
        var notes = string.IsNullOrWhiteSpace(Notes) ? null : Notes;

        if (_folder is { } f)
        {
            f.Name = name;
            f.Credentials = creds;
            f.Gateway = gw;
            f.Notes = notes;
        }
        else if (_host is { } h)
        {
            ScrubOldInline(h.Credentials, creds);
            h.Name = name;
            h.Address = Address.Trim();
            h.Port = ParsePort(PortText);
            h.Protocol = Protocol;
            h.Credentials = creds;
            h.Gateway = gw;
            h.Notes = notes;
            h.Rdp.Width = ParseInt(WidthText);
            h.Rdp.Height = ParseInt(HeightText);
            h.Rdp.FullScreen = FullScreen;
            h.Rdp.RedirectClipboard = RedirectClipboard;
            h.Rdp.RedirectDrives = RedirectDrives;
            h.Rdp.RedirectPrinters = RedirectPrinters;
            h.Rdp.AdminSession = AdminSession;
            h.Ssh.TerminalFont = string.IsNullOrWhiteSpace(TerminalFont) ? null : TerminalFont.Trim();
            h.Ssh.FontSize = ParseInt(FontSizeText) ?? 13;
            h.Ssh.AgentForwarding = AgentForwarding;
            h.Vnc.ScaleToFit = VncScaleToFit;
            h.Vnc.ShareClipboard = VncShareClipboard;
            h.Vnc.ViewOnly = VncViewOnly;
        }
        _newCustomPassword = null;
        return true;
    }

    private string? Validate(out string section)
    {
        section = "General";
        if (string.IsNullOrWhiteSpace(Name)) return Loc.Get("Props_ErrorName");
        if (IsHost)
        {
            if (string.IsNullOrWhiteSpace(Address)) return Loc.Get("Props_ErrorAddress");
            if (PortText.Trim().Length > 0 && ParsePort(PortText) is null) return Loc.Get("Props_ErrorPort");
        }

        section = "Credentials";
        if (CredentialMode == CredentialMode.Vault && SelectedVaultCredential is null) return Loc.Get("Props_ErrorVault");
        if (IsGatewayApplicable && GatewayMode == GatewayMode.On)
        {
            if (string.IsNullOrWhiteSpace(GatewayHost)) return Loc.Get("Props_ErrorGatewayHost");
            if (ParsePort(GatewayPortText) is null) return Loc.Get("Props_ErrorPort");
        }

        section = "Display";
        if (IsHost && ((WidthText.Trim().Length > 0 && ParseInt(WidthText) is null) ||
                       (HeightText.Trim().Length > 0 && ParseInt(HeightText) is null) ||
                       (IsSsh && ParseInt(FontSizeText) is null)))
            return Loc.Get("Props_ErrorNumber");
        return null;
    }

    private CredentialRef BuildCredentials()
    {
        var current = _folder?.Credentials ?? _host!.Credentials;
        var result = new CredentialRef { Mode = CredentialMode };
        switch (CredentialMode)
        {
            case CredentialMode.Vault:
                result.VaultId = SelectedVaultCredential?.Id;
                break;
            case CredentialMode.Custom:
                var old = current.Inline;
                result.Inline = new Credential
                {
                    Id = old?.Id ?? Guid.NewGuid(),
                    Name = old?.Name ?? string.Empty,
                    Kind = IsSsh ? CredentialKind.Ssh : CredentialKind.Windows,
                    Username = NullIfEmpty(CustomUsername),
                    Domain = NullIfEmpty(CustomDomain),
                    // Empty box = keep the stored password.
                    Password = _newCustomPassword ?? old?.Password,
                    PrivateKeyPem = old?.PrivateKeyPem,
                    Passphrase = old?.Passphrase,
                };
                break;
        }
        return result;
    }

    private GatewaySettings BuildGateway()
    {
        var current = _folder?.Gateway ?? _host!.Gateway;
        if (!IsGatewayApplicable)
            return current; // SSH / VNC host: keep whatever was there, it is ignored by the resolver.

        var option = SelectedGatewayCredential ?? GatewayCredentialOptions[0];
        return new GatewaySettings
        {
            Mode = GatewayMode,
            Host = NullIfEmpty(GatewayHost.Trim()),
            Port = ParsePort(GatewayPortText) ?? 443,
            UseConnectionCredentials = UseConnectionCredentials,
            BypassForLocal = BypassForLocal,
            Credentials = option.Kind switch
            {
                GatewayCredentialKind.Vault => new CredentialRef { Mode = CredentialMode.Vault, VaultId = option.Credential?.Id },
                GatewayCredentialKind.Ask => new CredentialRef { Mode = CredentialMode.Ask },
                _ => new CredentialRef { Mode = CredentialMode.Inherit },
            },
        };
    }

    /// <summary>When a host stops using its inline credential, wipe the old secret strings we can reach.</summary>
    private static void ScrubOldInline(CredentialRef old, CredentialRef next)
    {
        if (old.Inline is { } inline && next.Inline is null)
        {
            inline.Password = null;
            inline.PrivateKeyPem = null;
            inline.Passphrase = null;
        }
    }

    // ---------------- inheritance preview ----------------

    private void RefreshInheritance()
    {
        InheritRows.Clear();
        InheritMoreText = null;

        List<HostEntry> hosts = _host is not null ? [_host] : FolderHosts(_folder!).ToList();

        const int max = 12;
        var node = (object?)_folder ?? _host!;
        var origCreds = _folder?.Credentials ?? _host!.Credentials;
        var origGw = _folder?.Gateway ?? _host!.Gateway;
        var origProtocol = _host?.Protocol;
        try
        {
            // Preview with the unsaved edits: swap them in, resolve, swap back.
            Swap(node, BuildCredentials(), BuildGateway());
            if (_host is not null) _host.Protocol = Protocol;
            foreach (var h in hosts.Take(max))
            {
                try
                {
                    var r = ConnectionResolver.Resolve(_doc, h.Id);
                    // The edited host shows its unsaved name; a null source means "set on the host" only when the
                    // host itself does not inherit, otherwise nothing up the tree sets it.
                    var hostName = h == _host && Name.Trim().Length > 0 ? Name.Trim() : h.Name;
                    InheritRows.Add(new InheritRow(hostName,
                        CredentialText(r.Credentials), SourceText(r.Credentials.SourceFolderId, h.Credentials.Mode != CredentialMode.Inherit),
                        GatewayText(r), r.Gateway.Enabled ? SourceText(r.Gateway.SourceFolderId, h.Gateway.Mode != GatewayMode.Inherit) : string.Empty));
                }
                catch (KeyNotFoundException)
                {
                    // New host not in the tree yet: nothing to preview.
                }
            }
        }
        finally
        {
            Swap(node, origCreds, origGw);
            if (_host is not null && origProtocol is { } p) _host.Protocol = p;
        }

        if (hosts.Count > max) InheritMoreText = Loc.Format("Props_InheritMore", hosts.Count - max);
        if (hosts.Count == 0) InheritMoreText = Loc.Get("Props_InheritNoHosts");
    }

    private static void Swap(object node, CredentialRef creds, GatewaySettings gw)
    {
        switch (node)
        {
            case Folder f: f.Credentials = creds; f.Gateway = gw; break;
            case HostEntry h: h.Credentials = creds; h.Gateway = gw; break;
        }
    }

    private static IEnumerable<HostEntry> FolderHosts(Folder folder) =>
        folder.Hosts.Concat(folder.Folders.SelectMany(FolderHosts));

    private string CredentialText(ResolvedCredential rc)
    {
        if (rc.Credential is null) return Loc.Get("Props_InheritAsk");
        var name = string.IsNullOrEmpty(rc.Credential.Name) ? Loc.Get("Props_InheritCustom") : rc.Credential.Name;
        return rc.MustPrompt ? Loc.Format("Props_InheritEmptySlot", name) : name;
    }

    private static string GatewayText(ResolvedConnection r) =>
        r.Gateway.Enabled ? HostAddress.Display(r.Gateway.Host, r.Gateway.Port) : Loc.Get("Props_InheritDirect");

    private string SourceText(Guid? folderId, bool setOnHost) =>
        folderId is { } id
            ? Loc.Format("Props_InheritFromFolder", FolderDisplayName(id))
            : Loc.Get(setOnHost ? "Props_InheritOnHost" : "Props_InheritNotSet");

    /// <summary>The folder being edited shows its unsaved name.</summary>
    private string FolderDisplayName(Guid id) =>
        _folder is { } f && f.Id == id && Name.Trim().Length > 0 ? Name.Trim() : _folderName(id) ?? "?";

    // ---------------- parsing ----------------

    private static int? ParsePort(string text) =>
        int.TryParse(text.Trim(), out var p) && p is > 0 and <= 65535 ? p : null;

    private static int? ParseInt(string text) =>
        int.TryParse(text.Trim(), out var v) && v > 0 ? v : null;

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
