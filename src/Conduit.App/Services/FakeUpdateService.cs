using System.Reflection;
using Conduit.Core.Updates;

namespace Conduit.App.Services;

/// <summary>
/// Stand-in update service so the Info and updates dialog works end to end.
/// TODO(JuniorPiet): replace with the Velopack implementation (channels "prod" / "test").
/// </summary>
public sealed class FakeUpdateService : IUpdateService
{
    public FakeUpdateService(UpdateChannel channel) => Channel = channel;

    public string CurrentVersion { get; } = ReadVersion();

    public UpdateChannel Channel { get; set; }

    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct)
    {
        await Task.Delay(700, ct);
        return null; // always up to date
    }

    public async Task DownloadAndRestartAsync(UpdateInfo info, IProgress<int>? progress, CancellationToken ct)
    {
        for (var i = 0; i <= 100; i += 10)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(i);
            await Task.Delay(120, ct);
        }
    }

    internal static string ReadVersion()
    {
        var info = typeof(FakeUpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(info)) return "0.0.0";
        var plus = info.IndexOf('+');
        return plus >= 0 ? info[..plus] : info;
    }
}
