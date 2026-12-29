using System.IO;
using Conduit.App.Services;
using Conduit.Core.Model;
using Conduit.Core.Sharing;
using Conduit.Core.Updates;

namespace Conduit.App.Tests;

internal static class TestDocs
{
    /// <summary>Root → folder "Acme" (vault credential "ADM Acme", gateway on) → host "srv01".</summary>
    public static ConnectionDocument Sample()
    {
        var slot = new Credential { Name = "ADM Acme", Username = "adm", Domain = "ACME", Password = "pw" };
        var acme = new Folder
        {
            Name = "Acme",
            Credentials = new CredentialRef { Mode = CredentialMode.Vault, VaultId = slot.Id },
            Gateway = new GatewaySettings { Mode = GatewayMode.On, Host = "gw.acme.example", Port = 443 },
        };
        acme.Hosts.Add(new HostEntry { Name = "srv01", Address = "srv01.acme.example" });
        var doc = new ConnectionDocument();
        doc.Root.Folders.Add(acme);
        doc.Vault.Add(slot);
        return doc;
    }

    /// <summary>Preview of an update that sends the stored password of <see cref="Sample"/> to another address.</summary>
    public static UpdatePreview RiskyUpdate()
    {
        var local = Sample();
        var master = MasterExport.CreateShareable(local, new ExportOptions());
        local.MasterDocumentId = master.MasterDocumentId;
        local.MasterNodeIds = [.. master.MasterNodeIds];
        master.Root.Folders[0].Hosts[0].Address = "203.0.113.9";
        master.Root.Folders[0].Hosts.Add(new HostEntry { Name = "srv02", Address = "srv02.acme.example" });
        master.Root.Folders.Add(new Folder { Name = "Lab" });
        return MasterExport.PreviewUpdate(local, master);
    }

    public static Func<Guid, string?> FolderNames(ConnectionDocument doc) =>
        id => doc.FindFolder(id) is { } f ? (f.Name.Length == 0 ? "/" : f.Name) : null;

    /// <summary>Settings in a temp file, so tests never read or write the user's %AppData% settings.</summary>
    public static AppSettingsService TempSettings() =>
        new(Path.Combine(Path.GetTempPath(), "conduit-tests", Guid.NewGuid().ToString("N"), "settings.json"));
}

internal sealed class FakeUpdates : IUpdateService
{
    public string CurrentVersion => "0.0.0-test";

    public UpdateChannel Channel { get; set; }

    public Task<UpdateInfo?> CheckAsync(CancellationToken ct) => Task.FromResult<UpdateInfo?>(null);

    public Task DownloadAndRestartAsync(UpdateInfo info, IProgress<int>? progress, CancellationToken ct) => Task.CompletedTask;
}

internal sealed class NoSessions : Conduit.App.Views.Sessions.ISessionFactory
{
    public Conduit.App.Views.Sessions.ISessionView Create(Conduit.App.Views.Sessions.SessionConnectRequest request) =>
        throw new NotSupportedException("No sessions in XAML tests.");
}
