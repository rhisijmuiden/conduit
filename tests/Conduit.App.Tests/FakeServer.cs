using System.IO;
using Conduit.App.Remote;
using Conduit.App.Services;
using Conduit.App.ViewModels;
using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Sharing;

namespace Conduit.App.Tests;

/// <summary>A server and its sign-in in memory. Counts what the app asks for.</summary>
internal sealed class FakeServer : IServerClient, IServerSignIn
{
    public const string Url = "https://conduit.example.com/";
    public const string User = "piet@example.com";

    public static ServerInfo Info(string tenant = "11111111-1111-4111-8111-111111111111") =>
        new("Acme Conduit", "1.0", ServerInfo.CurrentApiVersion, tenant, "22222222-2222-4222-8222-222222222222",
            "api://22222222-2222-4222-8222-222222222222/access_as_user");

    /// <summary>For tests that never talk to a server.</summary>
    public static ServerServices Services() => new FakeServer().For(Path.GetTempPath(), TimeProvider.System);

    /// <summary>The same PC for every view model of a test.</summary>
    public ApprovedServers Approved { get; set; } = new(TestDocs.TempSettings());

    public ServerServices For(string folder, TimeProvider clock) => new(this, this, folder, clock, Approved);

    public ServerInfo CurrentInfo { get; set; } = Info();

    /// <summary>The administrator's document; changing it changes what the server sends.</summary>
    public ConnectionDocument Master { get; set; } = SampleMaster();

    private static ConnectionDocument SampleMaster()
    {
        var doc = TestDocs.Sample();
        doc.Root.Folders[0].Gateway.UseConnectionCredentials = true;
        return doc;
    }

    public string ETag { get; set; } = "\"1\"";
    public ServerError? InfoError { get; set; }
    public ServerError? TreeError { get; set; }
    public bool CanSignInSilently { get; set; } = true;
    public string Account { get; set; } = User;

    /// <summary>When set, the list only arrives when this completes.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public int Reads { get; private set; }
    public int SilentSignIns { get; private set; }
    public List<bool> SignIns { get; } = [];
    public string? LastETag { get; private set; }

    public async Task<ServerInfo> GetInfoAsync(Uri address, CancellationToken ct)
    {
        await Task.Yield();
        return InfoError is { } error ? throw new ServerException(error) : CurrentInfo;
    }

    public async Task<ServerTree?> GetConnectionsAsync(Uri address, string accessToken, string? etag, CancellationToken ct)
    {
        Reads++;
        LastETag = etag;
        if (Hold is { } hold) await hold.Task;   // ignores the cancellation: an answer can arrive just too late
        else await Task.Yield();
        if (TreeError is { } error) throw new ServerException(error);
        return etag == ETag ? null : new ServerTree(RemoteConnections.FromDocument(MasterExport.CreateShareable(Master, new ExportOptions())), ETag);
    }

    public Task<ServerToken?> SignInSilentAsync(ServerLink link, CancellationToken ct)
    {
        SilentSignIns++;
        return Task.FromResult(CanSignInSilently ? new ServerToken("token", Account) : null);
    }

    public Task<ServerToken> SignInAsync(ServerLink link, bool chooseAccount, CancellationToken ct)
    {
        SignIns.Add(chooseAccount);
        return Task.FromResult(new ServerToken("token", Account));
    }
}

internal sealed class FakeDialogs : DialogService
{
    public List<string> Alerts { get; } = [];
    public List<UpdateOverviewViewModel> Updates { get; } = [];
    public bool ApplyUpdates { get; set; } = true;
    public PropertiesViewModel? Properties { get; private set; }
    public Queue<CredentialPromptResult> Credentials { get; } = [];
    public List<string> CredentialMessages { get; } = [];
    public List<string> Questions { get; } = [];
    public DialogChoice Answer { get; set; } = DialogChoice.Primary;
    public int CredentialPrompts { get; private set; }
    public bool Open { get; set; }

    /// <summary>Runs while a question is on the screen.</summary>
    public Action? DuringUpdate { get; set; }

    public override bool AnyOpen => Open;

    public override void Alert(string title, string message) => Alerts.Add(message);

    public override DialogChoice Ask(string title, string message, string primary, string? secondary = null, bool danger = false, string? cancel = null)
    {
        Questions.Add(message);
        return Answer;
    }

    public override bool ConfirmUpdate(UpdateOverviewViewModel vm)
    {
        Updates.Add(vm);
        DuringUpdate?.Invoke();
        return ApplyUpdates;
    }

    public (string Current, string New) NewPassword { get; set; }

    public override (char[] Current, char[] New)? AskChangePassword() => (NewPassword.Current.ToCharArray(), NewPassword.New.ToCharArray());

    public List<AccountCheckViewModel> AccountChecks { get; } = [];
    public bool UseAccounts { get; set; } = true;
    public Action? DuringAccount { get; set; }

    public override bool ConfirmAccount(AccountCheckViewModel vm)
    {
        AccountChecks.Add(vm);
        DuringAccount?.Invoke();
        return UseAccounts;
    }

    public override bool ShowProperties(PropertiesViewModel vm)
    {
        Properties = vm;
        return false;
    }

    public override CredentialPromptResult? AskCredential(string title, string message, Credential? prefill, bool canSaveToVault, bool askDomain = true)
    {
        CredentialPrompts++;
        CredentialMessages.Add(message);
        return Credentials.TryDequeue(out var answer) ? answer : null;
    }

    public override Task CancelAllAsync() => Task.CompletedTask;
}

internal sealed class FakeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
