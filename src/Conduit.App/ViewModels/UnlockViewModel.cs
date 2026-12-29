using System.Collections.ObjectModel;
using System.IO;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using Conduit.App.Localization;
using Conduit.App.Services;
using Conduit.Core.Storage;

namespace Conduit.App.ViewModels;

public enum UnlockMode { Welcome, Open, Create }

/// <summary>
/// Start / lock screen: open a file with its master password, or create a new one.
/// Passwords arrive as SecureString from the view and are converted to char arrays that the
/// DocumentSession owns (and wipes) from then on.
/// </summary>
public sealed partial class UnlockViewModel : ObservableObject
{
    public const int MinPasswordLength = 10;

    private readonly Func<DocumentSession, Task> _onUnlocked;

    public UnlockViewModel(Func<DocumentSession, Task> onUnlocked) => _onUnlocked = onUnlocked;

    public ObservableCollection<string> RecentFiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpenMode), nameof(IsCreateMode), nameof(IsWelcomeMode))]
    private UnlockMode _mode = UnlockMode.Welcome;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName), nameof(FolderPath))]
    private string? _filePath;

    [ObservableProperty]
    private string? _errorText;

    /// <summary>Why the lock screen shows, when the user did not lock the file themselves.</summary>
    [ObservableProperty]
    private string? _noticeText;

    [ObservableProperty]
    private bool _isBusy;

    public bool IsOpenMode => Mode == UnlockMode.Open;

    public bool IsCreateMode => Mode == UnlockMode.Create;

    public bool IsWelcomeMode => Mode == UnlockMode.Welcome;

    public string FileName => FilePath is null ? string.Empty : Path.GetFileName(FilePath);

    public string FolderPath => FilePath is null ? string.Empty : Path.GetDirectoryName(FilePath) ?? string.Empty;

    public void ShowOpen(string path, string? notice = null)
    {
        NoticeText = notice;
        FilePath = path;
        ErrorText = null;
        Mode = UnlockMode.Open;
    }

    public void ShowCreate(string path)
    {
        FilePath = path;
        ErrorText = null;
        Mode = UnlockMode.Create;
    }

    public void ShowWelcome()
    {
        ErrorText = null;
        Mode = UnlockMode.Welcome;
    }

    public void SetRecent(IEnumerable<string> files)
    {
        RecentFiles.Clear();
        foreach (var f in files) RecentFiles.Add(f);
    }

    public async Task UnlockAsync(SecureString password)
    {
        if (FilePath is null || IsBusy) return;
        if (password.Length == 0)
        {
            ErrorText = Loc.Get("Unlock_ErrorEmpty");
            return;
        }

        IsBusy = true;
        ErrorText = null;
        var chars = SecretText.ToChars(password);
        try
        {
            var session = await DocumentSession.OpenAsync(FilePath, chars);
            chars = null; // owned by the session now
            await _onUnlocked(session);
        }
        catch (WrongPasswordException)
        {
            ErrorText = Loc.Get("Unlock_ErrorWrongPassword");
        }
        catch (CorruptFileException)
        {
            ErrorText = Loc.Get("Unlock_ErrorCorrupt");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorText = Loc.Format("Unlock_ErrorIo", ex.Message);
        }
        finally
        {
            SecretText.Clear(chars);
            IsBusy = false;
        }
    }

    public async Task CreateAsync(SecureString password, SecureString confirm)
    {
        if (FilePath is null || IsBusy) return;
        if (password.Length < MinPasswordLength)
        {
            ErrorText = Loc.Format("Unlock_ErrorTooShort", MinPasswordLength);
            return;
        }

        var chars = SecretText.ToChars(password);
        if (PasswordPolicy.IsTooCommon(chars))
        {
            SecretText.Clear(chars);
            ErrorText = Loc.Get("Unlock_ErrorCommon");
            return;
        }

        var confirmChars = SecretText.ToChars(confirm);
        try
        {
            if (!SecretText.Equal(chars, confirmChars))
            {
                ErrorText = Loc.Get("Unlock_ErrorMismatch");
                return;
            }

            IsBusy = true;
            ErrorText = null;
            var session = await DocumentSession.CreateAsync(FilePath, chars);
            chars = null;
            await _onUnlocked(session);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorText = Loc.Format("Unlock_ErrorIo", ex.Message);
        }
        finally
        {
            SecretText.Clear(chars);
            SecretText.Clear(confirmChars);
            IsBusy = false;
        }
    }
}
