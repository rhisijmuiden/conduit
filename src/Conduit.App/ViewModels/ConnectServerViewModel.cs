using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Conduit.App.Localization;
using Conduit.App.Remote;
using Conduit.App.Services;
using Conduit.Core.Model;
using Conduit.Core.Remote;

namespace Conduit.App.ViewModels;

public enum ConnectStep { Address, SignIn }

/// <summary>
/// Links a new file to a server: address, sign in, and then the master password (the "create" page of
/// <see cref="UnlockViewModel"/>). Nothing is written before that last step.
/// </summary>
public sealed partial class ConnectServerViewModel(ServerServices server, DialogService dialogs, UnlockViewModel unlock) : ObservableObject
{
    private CancellationTokenSource? _running;
    private Uri? _uri;
    private ServerInfo? _info;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAddressStep), nameof(IsSignInStep))]
    private ConnectStep _step;

    public bool IsAddressStep => Step == ConnectStep.Address;

    public bool IsSignInStep => Step == ConnectStep.SignIn;

    /// <summary>As typed.</summary>
    [ObservableProperty]
    private string _address = string.Empty;

    [ObservableProperty]
    private string _serverName = string.Empty;

    /// <summary>The address that was checked.</summary>
    [ObservableProperty]
    private string _serverUrl = string.Empty;

    /// <summary>Where the new file will be.</summary>
    [ObservableProperty]
    private string _targetPath = string.Empty;

    [ObservableProperty]
    private string? _noticeText;

    [ObservableProperty]
    private string? _errorText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(SignInCommand))]
    private bool _isBusy;

    partial void OnAddressChanged(string value) => ErrorText = null;

    public void Start()
    {
        Cancel();
        Step = ConnectStep.Address;
        NoticeText = null;
        ErrorText = null;
    }

    /// <summary>Stops a check or sign-in that is still running; its result is dropped.</summary>
    public void Cancel() => _running?.Cancel();

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private Task CheckAsync() => RunAsync(async ct =>
    {
        if (ServerSync.ParseAddress(Address) is not { } uri)
        {
            ErrorText = Loc.Get("Link_ErrorAddress");
            return;
        }

        var info = await server.Reader.GetInfoAsync(uri, ct);
        ct.ThrowIfCancellationRequested();
        _uri = uri;
        _info = info;
        ServerName = ServerText.Name(info.Name, uri.AbsoluteUri);
        ServerUrl = uri.AbsoluteUri;
        NoticeText = null;

        var path = LinkedFiles.PathFor(server.FilesFolder, uri);
        if (File.Exists(path))
        {
            unlock.ShowOpenLinked(path, uri, info, Loc.Format("Link_FileExists", ServerName));
            return;
        }
        TargetPath = path;
        Step = ConnectStep.SignIn;
    });

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private Task SignInAsync() => RunAsync(async ct =>
    {
        if (_uri is not { } uri || _info is not { } info) return;
        var link = ServerSync.CreateLink(uri, info);
        link.Name = ServerName;
        var result = await server.Reader.ReadAsync(link, documentId: null, SignInMode.Interactive, ct);
        ct.ThrowIfCancellationRequested();
        if (result.Tree is not { } tree)
        {
            ErrorText = Loc.Format("Link_ErrorNoAccess", DisplayText.Clean(result.Account));
            return;
        }

        var document = new ConnectionDocument { Server = link };
        try
        {
            // There are no stored accounts yet, but a server can still ask for your local drives.
            var preview = ServerSync.Preview(document, tree.Connections);
            if (preview.ReviewCount > 0 && !dialogs.ConfirmUpdate(UpdateOverviewViewModel.ForServer(preview, ServerName))) return;
            ServerSync.Apply(document, tree.Connections);
        }
        catch (Exception ex) when (ServerRefreshErrors.IsUnusableTree(ex))
        {
            throw new ServerException(ServerError.InvalidResponse);
        }
        link.Account = result.Account;
        link.ETag = tree.ETag;
        link.LastRefreshUtc = server.Clock.GetUtcNow();
        unlock.ShowCreateLinked(LinkedFiles.FreePathFor(server.FilesFolder, uri), document, ServerName);
    });

    /// <summary>The file with the server's name belongs to something else, or its password is lost: use a new one next to it.</summary>
    public void UseNewFile(string? notice)
    {
        if (_uri is not { } uri) return;
        TargetPath = LinkedFiles.FreePathFor(server.FilesFolder, uri);
        ErrorText = null;
        NoticeText = notice;
        Step = ConnectStep.SignIn;
        unlock.Mode = UnlockMode.Connect;
    }

    [RelayCommand]
    private void Back()
    {
        Cancel();
        if (Step == ConnectStep.SignIn) Start();
        else unlock.ShowWelcome();
    }

    private bool IsNotBusy() => !IsBusy;

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorText = null;
        using var cts = new CancellationTokenSource();
        _running = cts;
        try
        {
            await action(cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ServerException ex)
        {
            if (!cts.IsCancellationRequested) ErrorText = ServerText.Describe(ex);
        }
        finally
        {
            _running = null;
            IsBusy = false;
        }
    }
}
