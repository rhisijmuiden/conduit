using System.IO;
using System.Windows;
using Conduit.App.Localization;
using Conduit.App.ViewModels;
using Conduit.App.Views.Dialogs;
using Conduit.Core.Model;
using Microsoft.Win32;

namespace Conduit.App.Services;

public enum DialogChoice { Primary, Secondary, Cancel }

/// <summary>Credential typed at connect time. <see cref="SaveToVault"/>: also store it in the vault slot it was asked for.</summary>
public sealed record CredentialPromptResult(Credential Credential, bool SaveToVault);

/// <summary>
/// Opens the app's dialogs owned by the main window. View models never create windows themselves. Members are virtual so
/// tests can answer without a window.
/// </summary>
public class DialogService
{
    public const string FileFilterKey = "Dialog_FileFilter";

    private static Window? Owner => Application.Current?.MainWindow is { IsLoaded: true } w ? w : null;

    public virtual DialogChoice Ask(string title, string message, string primary, string? secondary = null, bool danger = false, string? cancel = null)
    {
        var dlg = new MessageDialog(title, message, primary, secondary, cancel ?? Loc.Get("Common_Cancel"), danger) { Owner = Owner };
        dlg.ShowDialog();
        return dlg.Choice;
    }

    public bool Confirm(string title, string message, string confirm, bool danger = false) =>
        Ask(title, message, confirm, null, danger) == DialogChoice.Primary;

    public virtual void Alert(string title, string message)
    {
        var dlg = new MessageDialog(title, message, Loc.Get("Common_Ok"), null, null, false) { Owner = Owner };
        dlg.ShowDialog();
    }

    public string? PickOpenFile(string? titleKey = null)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.Get(titleKey ?? "Dialog_OpenTitle"),
            Filter = Loc.Get(FileFilterKey),
            CheckFileExists = true,
        };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public string? PickSaveFile(string suggestedName, string? titleKey = null)
    {
        var dlg = new SaveFileDialog
        {
            Title = Loc.Get(titleKey ?? "Dialog_SaveTitle"),
            Filter = Loc.Get(FileFilterKey),
            FileName = suggestedName,
            DefaultExt = ".cdx",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public virtual bool ShowProperties(PropertiesViewModel vm) =>
        new PropertiesWindow(vm) { Owner = Owner }.ShowDialog() == true;

    public bool ShowGroup(GroupEditViewModel vm) => new GroupWindow(vm) { Owner = Owner }.ShowDialog() == true;

    public void ShowExport(ExportViewModel vm) => new ExportWindow(vm) { Owner = Owner }.ShowDialog();

    /// <summary>Shows what an update from a master file changes. True = apply it.</summary>
    public virtual bool ConfirmUpdate(UpdateOverviewViewModel vm) => new UpdateOverviewWindow(vm) { Owner = Owner }.ShowDialog() == true;

    /// <summary>Shows where a filled-in account goes before its first use. True = use it.</summary>
    public virtual bool ConfirmAccount(AccountCheckViewModel vm) => new AccountCheckWindow(vm) { Owner = Owner }.ShowDialog() == true;

    public void ShowInfo(InfoViewModel vm) => new InfoWindow(vm) { Owner = Owner }.ShowDialog();

    /// <summary>Any dialog on top of the main window, also a file picker or a question from a session.</summary>
    public virtual bool AnyOpen => OpenDialogs.AnyOpen();

    /// <summary>Cancels every open dialog (auto-lock). Returns when the code that opened them has continued.</summary>
    public virtual Task CancelAllAsync() => OpenDialogs.CancelAllAsync();

    /// <summary>Asks for one password. Caller owns and must clear the returned array.</summary>
    public char[]? AskPassword(string title, string message)
    {
        var dlg = new PasswordPromptWindow(title, message) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.Password : null;
    }

    /// <summary>Asks current + new master password. Caller owns and must clear both arrays.</summary>
    public virtual (char[] Current, char[] New)? AskChangePassword()
    {
        var dlg = new ChangePasswordWindow { Owner = Owner };
        return dlg.ShowDialog() == true && dlg.Current is not null && dlg.New is not null ? (dlg.Current, dlg.New) : null;
    }

    /// <summary>Asks credentials at connect time. The result is used for this session only and never stored.</summary>
    public virtual CredentialPromptResult? AskCredential(string title, string message, Credential? prefill, bool canSaveToVault, bool askDomain = true)
    {
        var dlg = new CredentialPromptWindow(title, message, prefill, canSaveToVault, askDomain) { Owner = Owner };
        return dlg.ShowDialog() == true ? dlg.Result : null;
    }

    public static string SuggestFileName(string? currentPath, string fallback) =>
        currentPath is null ? fallback : Path.GetFileName(currentPath);
}
