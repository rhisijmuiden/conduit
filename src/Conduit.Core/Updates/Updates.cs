namespace Conduit.Core.Updates;

/// <summary>Maps to Velopack channels "prod" and "test" (git branches main / test).</summary>
public enum UpdateChannel { Production, Test }

public sealed record UpdateInfo(string Version, string? ReleaseNotesMarkdown);

public interface IUpdateService
{
    string CurrentVersion { get; }
    UpdateChannel Channel { get; set; }
    Task<UpdateInfo?> CheckAsync(CancellationToken ct);
    Task DownloadAndRestartAsync(UpdateInfo info, IProgress<int>? progress, CancellationToken ct);
}
