using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Conduit.Core.Updates;

namespace Conduit.App.Services;

/// <summary>Per-user app preferences. Holds no secrets: credentials live only in the encrypted .cdx file.</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = ThemeService.Dark;
    public string Language { get; set; } = "en";
    public UpdateChannel Channel { get; set; } = UpdateChannel.Production;

    /// <summary>Optional GitHub token for update checks, DPAPI protected (see UpdateToken). Never plain text.</summary>
    public string? UpdateTokenProtected { get; set; }
    public bool ReopenLastFile { get; set; } = true;
    public string? LastFile { get; set; }
    public List<string> RecentFiles { get; set; } = [];

    /// <summary>Lock the open file when Windows locks, the user is switched or the PC goes to sleep.</summary>
    public bool LockWithWindows { get; set; } = true;

    /// <summary>Lock the open file after this many minutes without keyboard or mouse input. 0 = never.</summary>
    public int LockAfterIdleMinutes { get; set; } = 15;
    public double SidebarWidth { get; set; } = 300;
}

public sealed class AppSettingsService
{
    private const int MaxRecent = 8;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;

    public AppSettingsService()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Conduit", "settings.json"))
    {
    }

    /// <summary>Settings stored at <paramref name="path"/> (tests use a temp file, never the user's settings).</summary>
    public AppSettingsService(string path)
    {
        _path = path;
        Current = Load();
    }

    public AppSettings Current { get; }

    public string FilePath => _path;

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(Current, JsonOptions));
        }
        catch (IOException)
        {
            // Preferences are best effort; never block the user on them.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void AddRecent(string path)
    {
        Current.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Current.RecentFiles.Insert(0, path);
        if (Current.RecentFiles.Count > MaxRecent)
            Current.RecentFiles.RemoveRange(MaxRecent, Current.RecentFiles.Count - MaxRecent);
        Current.LastFile = path;
        Save();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), JsonOptions) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
    }
}
