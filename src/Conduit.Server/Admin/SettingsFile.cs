using System.Text.Json;
using System.Text.Json.Nodes;

namespace Conduit.Server.Admin;

/// <summary>What the settings page changes. <c>null</c> = not set.</summary>
internal sealed record AdminSettings(string? Name, Guid? TenantId, Guid? ClientId, string? ClientSecret, Guid? AdminGroupId, string? AdminGroupName);

/// <summary>The JSON file the settings page writes. It holds the client secret, so only the service account can read it.</summary>
internal static class SettingsFile
{
    /// <summary>Settings the page writes, by configuration key.</summary>
    public static readonly string[] Keys =
        ["Server:Name", "Entra:TenantId", "Entra:ClientId", "Entra:ClientSecret", "Entra:AdminGroupId", "Entra:AdminGroupName"];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static async Task SaveAsync(string path, AdminSettings s, CancellationToken ct)
    {
        var json = new JsonObject
        {
            ["Server"] = new JsonObject { ["Name"] = s.Name },
            ["Entra"] = new JsonObject
            {
                ["TenantId"] = s.TenantId?.ToString(),
                ["ClientId"] = s.ClientId?.ToString(),
                ["ClientSecret"] = s.ClientSecret,
                ["AdminGroupId"] = s.AdminGroupId?.ToString(),
                ["AdminGroupName"] = s.AdminGroupName,
            },
        };
        // A new file that takes the place of the old one: a crash halfway leaves the old settings.
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var file = new FileStream(temp, options))
            {
                await file.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(json, Indented), ct);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);   // nothing there after the move
        }
    }
}
