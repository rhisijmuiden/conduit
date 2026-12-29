using System.Collections.ObjectModel;
using System.IO;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Model;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;

namespace Conduit.App.ViewModels;

public sealed partial class FolderChip : ObservableObject
{
    public FolderChip(Folder folder) => Folder = folder;

    public Folder Folder { get; }

    public string Name => Folder.Name;

    [ObservableProperty]
    private bool _isIncluded = true;
}

public sealed record SlotPreview(string Name, string? Username);

/// <summary>
/// "Export without credentials": builds a shareable master file through <see cref="MasterExport.CreateShareable"/>.
/// Passwords and SSH keys are never part of it; the colleague fills in the named empty slots.
/// </summary>
public sealed partial class ExportViewModel : ObservableObject
{
    private readonly ConnectionDocument _doc;
    private readonly DialogService _dialogs;
    private readonly string _sourceName;
    private ConnectionDocument? _preview;

    public ExportViewModel(ConnectionDocument doc, string sourceFileName, DialogService dialogs)
    {
        _doc = doc;
        _dialogs = dialogs;
        _sourceName = Path.GetFileNameWithoutExtension(sourceFileName);
        foreach (var f in doc.Root.Folders)
        {
            var chip = new FolderChip(f);
            chip.PropertyChanged += (_, _) => RefreshPreview();
            Folders.Add(chip);
        }
        RefreshPreview();
    }

    public ObservableCollection<FolderChip> Folders { get; } = [];

    public ObservableCollection<SlotPreview> Slots { get; } = [];

    [ObservableProperty]
    private bool _includeGateways = true;

    [ObservableProperty]
    private bool _includeUsernames;

    [ObservableProperty]
    private bool _includeNotes = true;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    private string? _errorText;

    [ObservableProperty]
    private bool _isBusy;

    public bool HasSlots => Slots.Count > 0;

    partial void OnIncludeGatewaysChanged(bool value) => RefreshPreview();

    partial void OnIncludeUsernamesChanged(bool value) => RefreshPreview();

    partial void OnIncludeNotesChanged(bool value) => RefreshPreview();

    private ExportOptions BuildOptions() => new()
    {
        IncludeGateways = IncludeGateways,
        IncludeUsernames = IncludeUsernames,
        IncludeNotes = IncludeNotes,
        FolderIds = Folders.All(f => f.IsIncluded)
            ? null
            : Folders.Where(f => f.IsIncluded).Select(f => f.Folder.Id).ToHashSet(),
    };

    private void RefreshPreview()
    {
        _preview = MasterExport.CreateShareable(_doc, BuildOptions());
        Slots.Clear();
        foreach (var slot in _preview.Vault.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
            Slots.Add(new SlotPreview(slot.Name, slot.Username));
        SummaryText = Loc.Format("Export_Summary",
            Loc.Plural("Count_Folder", _preview.EnumerateFolders().Count()), Loc.Plural("Count_Host", _preview.EnumerateHosts().Count()),
            Loc.Plural("Count_EmptyCredential", _preview.Vault.Count));
        OnPropertyChanged(nameof(HasSlots));
    }

    /// <summary>Saves the export. True = done, close the dialog.</summary>
    public async Task<bool> ExportAsync(SecureString password, SecureString confirm)
    {
        if (IsBusy) return false;
        if (password.Length < UnlockViewModel.MinPasswordLength)
        {
            ErrorText = Loc.Format("Export_ErrorPassword", UnlockViewModel.MinPasswordLength);
            return false;
        }

        var chars = SecretText.ToChars(password);
        if (PasswordPolicy.IsTooCommon(chars))
        {
            SecretText.Clear(chars);
            ErrorText = Loc.Get("Unlock_ErrorCommon");
            return false;
        }

        var confirmChars = SecretText.ToChars(confirm);
        try
        {
            if (!SecretText.Equal(chars, confirmChars))
            {
                ErrorText = Loc.Get("Unlock_ErrorMismatch");
                return false;
            }

            var path = _dialogs.PickSaveFile(Loc.Format("Export_DefaultName", _sourceName), "Export_SaveTitle");
            if (path is null) return false;

            IsBusy = true;
            ErrorText = null;
            // Build again right before saving so the file matches the options exactly.
            var shareable = MasterExport.CreateShareable(_doc, BuildOptions());
            await ConnectionFile.SaveAsync(path, shareable, chars);
            _dialogs.Alert(Loc.Get("Export_Title"), Loc.Format("Export_Done", Path.GetFileName(path)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorText = Loc.Format("File_SaveFailed", ex.Message);
            return false;
        }
        finally
        {
            SecretText.Clear(chars);
            SecretText.Clear(confirmChars);
            IsBusy = false;
        }
    }
}
