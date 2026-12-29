using Conduit.Core.Model;
using Conduit.Core.Storage;
using Conduit.Server.Access;
using Conduit.Server.Commands;
using Conduit.Server.Storage;

namespace Conduit.Server.Tests;

public sealed class CommandLineTests(Database db) : IClassFixture<Database>, IDisposable
{
    private const string Password = "correct horse battery";
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly Guid Group = Guid.NewGuid();
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("conduit-test-");

    public void Dispose() => _folder.Delete(recursive: true);

    private async Task<(int Code, string Output, string Error)> RunAsync(string[] args, string password = Password)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await new CommandLine(output, error, password.ToCharArray, () => db.ConnectionString).RunAsync(args, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private async Task<string> SaveAsync(ConnectionDocument doc)
    {
        var path = Path.Combine(_folder.FullName, $"{Guid.NewGuid():N}.cdx");
        await ConnectionFile.SaveAsync(path, doc, Password.AsMemory(), Ct);
        return path;
    }

    private async Task<StoredConnections> StoredAsync() => (await new ConnectionStore(db.Source).LoadAsync(Ct))!;

    [Theory]
    [InlineData("nonsense")]
    [InlineData("import")]
    [InlineData("import", "a.cdx", "--password=x")]
    [InlineData("import", "--notes")]
    [InlineData("grant", "/Acme")]
    [InlineData("grants", "x")]
    public async Task Wrong_use_shows_the_usage(params string[] args)
    {
        var (code, _, error) = await RunAsync(args);
        Assert.Equal(2, code);
        Assert.Contains("Conduit.Server import <file.cdx>", error);
    }

    [Theory]
    [InlineData("/Acme", "not-an-id", "edit", "Not a group id")]
    [InlineData("/Acme", "44444444-4444-4444-8444-444444444444", "2", "Unknown level")]
    [InlineData("/Acme", "44444444-4444-4444-8444-444444444444", "owner", "Unknown level")]
    public async Task Wrong_values_are_named(string folder, string group, string level, string message)
    {
        var (code, _, error) = await RunAsync(["grant", folder, group, level]);
        Assert.Equal(1, code);
        Assert.Contains(message, error);
    }

    [Fact]
    public async Task Import_strips_secrets_and_leaves_names_and_notes_out_unless_asked()
    {
        await db.ResetAsync();
        var s = new Sample();
        s.Dc01.Credentials = new CredentialRef { Mode = CredentialMode.Custom, Inline = new Credential { Username = "u", Password = "s3cret-inline" } };
        var file = await SaveAsync(s.Doc);

        var (code, output, error) = await RunAsync(["import", file]);
        Assert.Equal((0, ""), (code, error));
        Assert.Contains("Imported 3 folders, 4 hosts and 4 account names", output);
        var stored = await StoredAsync();
        Assert.Equal(s.Doc.DocumentId, stored.Connections.DocumentId);
        Assert.All(stored.Connections.Accounts, a => Assert.Null(a.Username));
        Assert.Null(stored.Connections.Root.Folders[0].Notes);

        Assert.Equal(0, (await RunAsync(["import", file, "--usernames", "--notes"])).Code);
        stored = await StoredAsync();
        Assert.Contains(stored.Connections.Accounts, a => a.Username == "adm-acme");
        Assert.Equal("acme notes", stored.Connections.Root.Folders[0].Notes);

        // The whole database as text.
        await using var command = db.Source.CreateCommand("""
            select coalesce((select string_agg(f::text, '') from folders f), '') || coalesce((select string_agg(h::text, '') from hosts h), '')
                || coalesce((select string_agg(a::text, '') from accounts a), '')
            """);
        Assert.DoesNotContain("s3cret", (string)(await command.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task Import_reports_what_is_wrong_with_the_file()
    {
        await db.ResetAsync();
        var s = new Sample();
        var file = await SaveAsync(s.Doc);
        Assert.Contains("File not found", (await RunAsync(["import", "/nowhere/x.cdx"])).Error);
        Assert.Contains("Wrong master password", (await RunAsync(["import", file], "wrong")).Error);
        Assert.Contains("No password", (await RunAsync(["import", file], "")).Error);

        s.Lab.Hosts.Add(s.Dc01);   // the same id twice
        Assert.Contains("same id twice", (await RunAsync(["import", await SaveAsync(s.Doc)])).Error);
        s.Lab.Hosts.Remove(s.Dc01);

        s.Doc.Server = new ServerLink { Url = "https://conduit.example.com/" };
        var linked = await SaveAsync(s.Doc);
        Assert.Contains("linked to a connection server", (await RunAsync(["import", linked])).Error);
        Assert.Null(await new ConnectionStore(db.Source).LoadAsync(Ct));
        Assert.Equal(0, (await RunAsync(["import", linked, "--replace"])).Code);
    }

    [Fact]
    public async Task Import_lists_the_rights_it_removes_and_guards_another_file()
    {
        await db.ResetAsync();
        var s = new Sample();
        await RunAsync(["import", await SaveAsync(s.Doc)]);
        await RunAsync(["grant", "/Lab", Group.ToString(), "connect"]);

        var (code, _, error) = await RunAsync(["import", await SaveAsync(new Sample().Doc)]);
        Assert.Equal(1, code);
        Assert.Contains("--replace", error);

        s.Doc.Root.Folders.Remove(s.Lab);
        var (_, output, _) = await RunAsync(["import", await SaveAsync(s.Doc)]);
        Assert.Contains($"/Lab  {Group}  connect", output);
        Assert.Empty((await StoredAsync()).Grants);
    }

    [Fact]
    public async Task Grant_list_and_revoke()
    {
        await db.ResetAsync();
        Assert.Contains("Run \"import\" first", (await RunAsync(["grant", "/", Group.ToString(), "edit"])).Error);
        var s = new Sample();
        await RunAsync(["import", await SaveAsync(s.Doc)]);
        Assert.Contains("no access rights", (await RunAsync(["grants"])).Output);

        Assert.Equal(0, (await RunAsync(["grant", "/Acme/Servers", Group.ToString(), "Edit"])).Code);
        Assert.Equal([new FolderGrant(s.Servers.Id, Group, AccessLevel.Edit)], (await StoredAsync()).Grants);
        Assert.Equal($"/Acme/Servers  {Group}  edit", (await RunAsync(["grants"])).Output.Trim());

        Assert.Contains("Folder not found: /Acme/Nope", (await RunAsync(["grant", "/Acme/Nope", Group.ToString(), "edit"])).Error);
        Assert.Contains("no access right", (await RunAsync(["revoke", "/Acme", Group.ToString()])).Error);
        Assert.Equal(0, (await RunAsync(["revoke", "/Acme/Servers/", Group.ToString()])).Code);
        Assert.Empty((await StoredAsync()).Grants);
    }

    [Fact]
    public async Task An_ambiguous_path_asks_for_the_id()
    {
        await db.ResetAsync();
        var s = new Sample();
        var twin = new Folder { Name = "Servers" };
        s.Acme.Folders.Add(twin);
        await RunAsync(["import", await SaveAsync(s.Doc)]);

        var (code, _, error) = await RunAsync(["grant", "/Acme/Servers", Group.ToString(), "edit"]);
        Assert.Equal(1, code);
        Assert.Contains(s.Servers.Id.ToString(), error);
        Assert.Contains(twin.Id.ToString(), error);

        Assert.Equal(0, (await RunAsync(["grant", twin.Id.ToString(), Group.ToString(), "edit"])).Code);
        Assert.Equal(twin.Id, (await StoredAsync()).Grants.Single().FolderId);
    }

    [Fact]
    public void A_path_can_contain_names_with_a_slash()
    {
        var root = new Folder { Folders = [new Folder { Name = "A", Folders = [new Folder { Name = "B" }] }, new Folder { Name = "A/B" }] };
        Assert.Equal(2, FolderPaths.Find(root, "/A/B").Count);
        Assert.Same(root, Assert.Single(FolderPaths.Find(root, "/")));
        Assert.Empty(FolderPaths.Find(root, "A"));
        Assert.Empty(FolderPaths.Find(root, ""));
    }

    [Theory]
    [InlineData("secret\r\nrest", "secret")]
    [InlineData("secret", "secret")]
    [InlineData(" spaces kept \n", " spaces kept ")]
    [InlineData("", "")]
    public void A_redirected_password_is_the_first_line(string input, string expected) =>
        Assert.Equal(expected, new string(PasswordInput.ReadLine(new StringReader(input))));
}
