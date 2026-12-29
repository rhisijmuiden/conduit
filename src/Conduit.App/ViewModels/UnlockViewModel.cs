using System.Collections.ObjectModel;
using System.IO;
using System.Security;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Conduit.App.Localization;
using Conduit.App.Remote;
using Conduit.App.Services;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Storage;

namespace Conduit.App.ViewModels;

public enum UnlockMode { Welcome, Open, Create, Connect }

/// <summary>
/// Start / lock screen: open a file with its master password, create a new one, or link one to a server.
/// Passwords arrive as SecureString from the view and are converted to char arrays that the
/// DocumentSession owns (and wipes) from then on.
/// </summary>
public sealed partial class UnlockViewModel : ObservableObject
{
    public const int MinPasswordLength = 10;

    private readonly Func<DocumentSession, Task> _onUnlocked;

    /// <summary>The new file gets this content (linked to a server); null = an empty file.</summary>
    private ConnectionDocument? _newDocument;

    /// <summary>The file to unlock must be linked to this server; null = any file.</summary>
    private (Uri Address, ServerInfo Info)? _expected;

    public UnlockViewModel(Func<DocumentSession, Task> onUnlocked, ServerServices server, DialogService dialogs)
    {
        _onUnlocked = onUnlocked;
        Connect = new ConnectServerViewModel(server, dialogs, this);
    }

    /// <summary>The "connect to server" pages.</summary>
    public ConnectServerViewModel Connect { get; }

    public ObservableCollection<string> RecentFiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpenMode), nameof(IsCreateMode), nameof(IsWelcomeMode), nameof(IsConnectMode))]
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

    public bool IsConnectMode => Mode == UnlockMode.Connect;

    /// <summary>Name of the server the new file is linked to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewLinked))]
    private string? _newServerName;

    public bool IsNewLinked => NewServerName is not null;

    /// <summary>Offer a new file next to the one that is asked for (its password can be lost).</summary>
    [ObservableProperty]
    private bool _canUseNewFile;

    // Leaving the connect pages in any way stops a sign-in that is still running.
    partial void OnModeChanged(UnlockMode value)
    {
        if (value != UnlockMode.Connect) Connect.Cancel();
    }

    public string FileName => FilePath is null ? string.Empty : Path.GetFileName(FilePath);

    public string FolderPath => FilePath is null ? string.Empty : Path.GetDirectoryName(FilePath) ?? string.Empty;

    public void ShowOpen(string path, string? notice = null)
    {
        ForgetServer();
        NoticeText = notice;
        FilePath = path;
        ErrorText = null;
        Mode = UnlockMode.Open;
    }

    /// <summary>Asks for the password of a file that should be linked to this server.</summary>
    public void ShowOpenLinked(string path, Uri address, ServerInfo info, string notice)
    {
        ShowOpen(path, notice);
        _expected = (address, info);
        CanUseNewFile = true;
    }

    /// <summary>Asks for a master password for a new file with the server's folders and hosts.</summary>
    public void ShowCreateLinked(string path, ConnectionDocument document, string serverName)
    {
        ShowCreate(path);
        _newDocument = document;
        NewServerName = serverName;
    }

    public void ShowConnect()
    {
        ForgetServer();
        ErrorText = null;
        Connect.Start();
        Mode = UnlockMode.Connect;
    }

    private void ForgetServer()
    {
        _newDocument = null;
        _expected = null;
        NewServerName = null;
        CanUseNewFile = false;
    }

    [RelayCommand]
    private void UseNewFile()
    {
        if (!IsBusy) Connect.UseNewFile(null);
    }

    private static bool IsLinkedTo(ConnectionDocument document, Uri address, ServerInfo info) =>
        document.Server is { } link && ServerSync.ParseAddress(link.Url) == address && ServerSync.SameIdentity(link, info);

    public void ShowCreate(string path)
    {
        ForgetServer();
        FilePath = path;
        ErrorText = null;
        Mode = UnlockMode.Create;
    }

    public void ShowWelcome()
    {
        ForgetServer();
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
            if (_expected is { } e && !IsLinkedTo(session.Document, e.Address, e.Info))
            {
                session.Dispose();
                Connect.UseNewFile(Loc.Format("Link_FileOther", FileName, Connect.ServerName));
                return;
            }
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
            var session = _newDocument is { } document
                ? await DocumentSession.CreateNewAsync(FilePath, document, chars)
                : await DocumentSession.CreateAsync(FilePath, chars);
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
