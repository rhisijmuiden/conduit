using System.Reflection;
using Conduit.Core.Updates;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;
using CoreUpdateInfo = Conduit.Core.Updates.UpdateInfo;

namespace Conduit.App.Services;

/// <summary>App-side extra for update services: false when running outside a Velopack install (dev run, xcopy).</summary>
public interface IUpdateInstallState
{
    bool IsInstalled { get; }
}

/// <summary>
/// Updates through Velopack from the GitHub releases of the Conduit repository.
/// Channel Production -> Velopack channel "prod" (stable releases), Test -> "test" (pre-releases included).
/// Outside a Velopack install every call is a no-op: <see cref="CheckAsync"/> returns null.
/// </summary>
public sealed class VelopackUpdateService : IUpdateService, IUpdateInstallState
{
    public const string RepositoryUrl = "https://github.com/rhisijmuiden/conduit";

    private readonly Func<string?> _accessToken;
    private readonly string? _installedChannel;
    private Velopack.UpdateInfo? _pending;
    private UpdateChannel _pendingChannel;

    /// <param name="accessToken">GitHub token for the private repository; null for anonymous access.</param>
    public VelopackUpdateService(UpdateChannel channel, Func<string?> accessToken)
    {
        Channel = channel;
        _accessToken = accessToken;
        var manager = CreateManager();
        IsInstalled = manager.IsInstalled;
        CurrentVersion = manager.CurrentVersion?.ToString() ?? AssemblyVersion();
        // Channel the installed package was built for ("prod" / "test"); null outside a Velopack install.
        _installedChannel = IsInstalled && VelopackLocator.IsCurrentSet ? VelopackLocator.Current.Channel : null;
    }

    /// <summary>
    /// A lower version is only accepted right after switching from Test back to Production, i.e. while the installed
    /// package still comes from the test channel. Once a production build is installed, Production never downgrades.
    /// </summary>
    internal static bool AllowDowngrade(UpdateChannel channel, string? installedChannel) =>
        channel == UpdateChannel.Production
        && installedChannel is not null
        && !string.Equals(installedChannel, ChannelName(UpdateChannel.Production), StringComparison.OrdinalIgnoreCase);

    public string CurrentVersion { get; }

    public bool IsInstalled { get; }

    public UpdateChannel Channel { get; set; }

    public static string ChannelName(UpdateChannel channel) => channel == UpdateChannel.Test ? "test" : "prod";

    public async Task<CoreUpdateInfo?> CheckAsync(CancellationToken ct)
    {
        _pending = null;
        if (!IsInstalled) return null;

        var channel = Channel;
        var info = await CreateManager().CheckForUpdatesAsync().WaitAsync(ct);
        if (info is null) return null;

        _pending = info;
        _pendingChannel = channel;
        var target = info.TargetFullRelease;
        return new CoreUpdateInfo(target.Version.ToString(), target.NotesMarkdown);
    }

    public async Task DownloadAndRestartAsync(CoreUpdateInfo info, IProgress<int>? progress, CancellationToken ct)
    {
        if (!IsInstalled) return;
        var manager = CreateManager();

        // The dialog may have switched channel since the check: check again so we never install from the wrong feed.
        if (_pending is null || _pendingChannel != Channel || _pending.TargetFullRelease.Version.ToString() != info.Version)
        {
            _pending = await manager.CheckForUpdatesAsync().WaitAsync(ct);
            _pendingChannel = Channel;
            if (_pending is null) return;
        }

        // Velopack verifies the downloaded package against the SHA in the release feed before applying it.
        // TODO(SecPiet): the feed itself is trusted as served by GitHub (no extra signature check on releases.*.json).
        await manager.DownloadUpdatesAsync(_pending, p => progress?.Report(p), ct);
        manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease);
    }

    private UpdateManager CreateManager()
    {
        var token = _accessToken();
        var source = new GithubSource(RepositoryUrl, string.IsNullOrWhiteSpace(token) ? null : token,
            prerelease: Channel == UpdateChannel.Test, downloader: null);
        var options = new UpdateOptions
        {
            ExplicitChannel = ChannelName(Channel),
            // Going back from Test to Production usually means a lower version number.
            AllowVersionDowngrade = AllowDowngrade(Channel, _installedChannel),
        };
        return new UpdateManager(source, options);
    }

    private static string AssemblyVersion()
    {
        var info = typeof(VelopackUpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(info)) return "0.0.0";
        var plus = info.IndexOf('+');
        return plus >= 0 ? info[..plus] : info;
    }
}
