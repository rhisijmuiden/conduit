using Conduit.Core.Model;
using Conduit.Core.Remote;
using Conduit.Core.Sharing;
using Conduit.Core.Storage;
using Conduit.Server.Access;
using Conduit.Server.Admin;
using Conduit.Server.Storage;
using Npgsql;

namespace Conduit.Server.Commands;

/// <summary>The commands for the administrator. Exit code 0 = done, 1 = failed, 2 = wrong use.</summary>
internal sealed class CommandLine(TextWriter output, TextWriter error, Func<char[]> readPassword, Func<string> connectionString)
{
    private const string Usage = """
        Conduit.Server                                      run the server
        Conduit.Server setup-code                           make a one-time code for the settings page (/admin/)
        Conduit.Server import <file.cdx> [--usernames] [--notes] [--replace]
                                                            load the folders and hosts of a file; asks for its
                                                            password, or reads it from the input
        Conduit.Server grant <folder> <group id> <connect|edit|manage>
        Conduit.Server revoke <folder> <group id>
        Conduit.Server grants                               list the access rights

        <folder> is a path like "/Acme/Servers" ("/" = everything) or a folder id.
        """;

    /// <summary>A mistake in the arguments or the data, with a message for the administrator.</summary>
    private sealed class CommandException(string message) : Exception(message);

    public async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        try
        {
            switch (args)
            {
                case ["--help" or "-h" or "help"]:
                    await output.WriteLineAsync(Usage);
                    return 0;
                case ["import", var file, .. var options] when !file.StartsWith("--", StringComparison.Ordinal)
                        && options.All(o => o is "--usernames" or "--notes" or "--replace"):
                    await WithStoreAsync(store => ImportAsync(store, file, options, ct), ct);
                    return 0;
                case ["grant", var folder, var group, var level]:
                    var grant = (Group: ParseGroup(group), Level: ParseLevel(level));
                    await WithStoreAsync(store => GrantAsync(store, folder, grant.Group, grant.Level, ct), ct);
                    return 0;
                case ["revoke", var folder, var group]:
                    var groupId = ParseGroup(group);
                    await WithStoreAsync(store => RevokeAsync(store, folder, groupId, ct), ct);
                    return 0;
                case ["setup-code"]:
                    await using (var database = NpgsqlDataSource.Create(connectionString()))
                    {
                        await Migrator.MigrateAsync(database, ct);
                        await output.WriteLineAsync(await new SetupCodes(database).CreateAsync(ct));
                    }
                    await output.WriteLineAsync($"Enter it on https://<this server>/admin/ within {SetupCodes.Lifetime.TotalMinutes} minutes. It works once.");
                    return 0;
                case ["grants"]:
                    await WithStoreAsync(store => ListAsync(store, ct), ct);
                    return 0;
                default:
                    await error.WriteLineAsync(Usage);
                    return 2;
            }
        }
        catch (PostgresException ex)
        {
            await error.WriteLineAsync($"The database refused the command: {ex.MessageText} ({ex.SqlState})");
        }
        catch (Exception ex) when (ex is CommandException or ConfigurationException or SchemaException or NpgsqlException or TimeoutException)
        {
            await error.WriteLineAsync(ex.Message);
        }
        return 1;
    }

    private async Task WithStoreAsync(Func<ConnectionStore, Task> action, CancellationToken ct)
    {
        await using var database = NpgsqlDataSource.Create(connectionString());
        await Migrator.MigrateAsync(database, ct);
        await action(new ConnectionStore(database));
    }

    private async Task ImportAsync(ConnectionStore store, string file, string[] options, CancellationToken ct)
    {
        var replace = options.Contains("--replace");
        var source = await OpenAsync(file, ct);
        // Such a file only has the folders that one colleague may see.
        if (source.Server is not null && !replace)
            throw new CommandException("This file is linked to a connection server, so it may not hold all folders. "
                + "Import the original file, or use --replace to import this one anyway.");

        var connections = RemoteConnections.FromDocument(MasterExport.CreateShareable(source, new ExportOptions
        {
            IncludeUsernames = options.Contains("--usernames"),
            IncludeNotes = options.Contains("--notes"),
        }));

        var before = await store.LoadAsync(ct);
        IReadOnlyList<FolderGrant> removed;
        try
        {
            removed = await store.ImportAsync(connections, replace, ct);
        }
        catch (OtherDocumentException ex)
        {
            throw new CommandException($"{ex.Message} Use --replace to replace them.");
        }

        var master = connections.ToMaster();
        await output.WriteLineAsync($"Imported {master.EnumerateFolders().Count()} folders, {master.EnumerateHosts().Count()} hosts "
            + $"and {connections.Accounts.Count} account names. No passwords or keys were stored.");
        if (removed.Count == 0)
            return;
        await output.WriteLineAsync("Removed access rights on folders that no longer exist:");
        var paths = before is null ? [] : FolderPaths.All(before.Connections.Root);
        foreach (var grant in removed)
            await output.WriteLineAsync("  " + Describe(grant, paths));
    }

    private async Task<ConnectionDocument> OpenAsync(string file, CancellationToken ct)
    {
        if (!File.Exists(file))
            throw new CommandException($"File not found: {file}");
        var password = readPassword();
        try
        {
            var source = await ConnectionFile.LoadAsync(file, password, ct);
            // The same checks a client does on a tree from a server: duplicate ids, missing parts.
            MasterExport.UpdateFromMaster(new ConnectionDocument(), source);
            return source;
        }
        catch (Exception ex) when (ex is WrongPasswordException or CorruptFileException or IOException or UnauthorizedAccessException)
        {
            throw new CommandException(ex.Message);
        }
        catch (ArgumentException) when (password.Length == 0)
        {
            throw new CommandException("No password was given.");
        }
        finally
        {
            Array.Clear(password);
        }
    }

    private async Task GrantAsync(ConnectionStore store, string folderText, Guid groupId, AccessLevel level, CancellationToken ct)
    {
        var (folder, paths) = await FindFolderAsync(store, folderText, ct);
        var grant = new FolderGrant(folder.Id, groupId, level);
        await store.GrantAsync(grant, ct);
        await output.WriteLineAsync($"Granted: {Describe(grant, paths)}");
    }

    private async Task RevokeAsync(ConnectionStore store, string folderText, Guid groupId, CancellationToken ct)
    {
        var (folder, paths) = await FindFolderAsync(store, folderText, ct);
        if (!await store.RevokeAsync(folder.Id, groupId, ct))
            throw new CommandException($"Group {groupId} has no access right on {paths[folder.Id]} itself. Run \"grants\" to see all rights.");
        await output.WriteLineAsync($"Revoked: {paths[folder.Id]}  {groupId}. Signed-in users lose access at their next refresh.");
    }

    private async Task ListAsync(ConnectionStore store, CancellationToken ct)
    {
        if (await store.LoadAsync(ct) is not { Grants.Count: > 0 } stored)
        {
            await output.WriteLineAsync("There are no access rights.");
            return;
        }
        var paths = FolderPaths.All(stored.Connections.Root);
        foreach (var line in stored.Grants.Select(g => Describe(g, paths)).Order(StringComparer.Ordinal))
            await output.WriteLineAsync(line);
    }

    private static async Task<(Folder Folder, Dictionary<Guid, string> Paths)> FindFolderAsync(ConnectionStore store, string text, CancellationToken ct)
    {
        if (await store.LoadAsync(ct) is not { } stored)
            throw new CommandException("There are no folders yet. Run \"import\" first.");
        var paths = FolderPaths.All(stored.Connections.Root);
        return FolderPaths.Find(stored.Connections.Root, text) switch
        {
            [var folder] => (folder, paths),
            [] => throw new CommandException($"Folder not found: {text}. A path starts with \"/\" and uses the exact names."),
            var several => throw new CommandException($"More than one folder is called {text}. Use the id of the folder instead:"
                + string.Concat(several.Select(f => $"{Environment.NewLine}  {f.Id}  ({f.Folders.Count} folders, {f.Hosts.Count} hosts)"))),
        };
    }

    private static string Describe(FolderGrant grant, Dictionary<Guid, string> paths) =>
        $"{paths.GetValueOrDefault(grant.FolderId, grant.FolderId.ToString())}  {grant.GroupId}  {grant.Level.ToString().ToLowerInvariant()}";

    private static Guid ParseGroup(string text) => Guid.TryParse(text, out var id) && id != Guid.Empty
        ? id
        : throw new CommandException($"Not a group id: {text}. Use the object id of the group in Entra ID.");

    private static AccessLevel ParseLevel(string text) => text.ToLowerInvariant() switch
    {
        "connect" => AccessLevel.Connect,
        "edit" => AccessLevel.Edit,
        "manage" => AccessLevel.Manage,
        _ => throw new CommandException($"Unknown level: {text}. Use connect, edit or manage."),
    };
}
