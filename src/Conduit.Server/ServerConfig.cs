using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Npgsql;

namespace Conduit.Server;

/// <summary>The configuration is not usable. The messages name settings, never their values.</summary>
internal sealed class ConfigurationException(IReadOnlyList<string> problems)
    : Exception("The configuration is not valid:" + string.Concat(problems.Select(p => $"{Environment.NewLine}  - {p}")))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>Validated settings. See <c>docs/SERVER.md</c> for the keys.</summary>
internal sealed class ServerConfig
{
    /// <summary>Path of an extra JSON file, so settings can live outside the program folder.</summary>
    public const string ConfigFileVariable = "CONDUIT_CONFIG";

    /// <summary>Setting with the path of the file that the settings page writes. Without it there is no page.</summary>
    private const string SettingsFileKey = "Server:SettingsFile";

    public required string Name { get; init; }
    public required string ConnectionString { get; init; }
    public required Guid TenantId { get; init; }
    public required Guid ClientId { get; init; }
    public Guid? AdminGroupId { get; init; }
    public string? ClientSecret { get; init; }

    /// <summary>Preferred over <see cref="ClientSecret"/> when both are set.</summary>
    public X509Certificate2? ClientCertificate { get; init; }

    /// <summary>Full path, or null when the settings page is off.</summary>
    public string? SettingsPath { get; init; }

    /// <summary>Microsoft sign-in is not set up yet, so there is only the settings page.</summary>
    public bool NeedsSetup => SetupProblems.Count > 0;

    /// <summary>What is missing or wrong in the Microsoft settings. Names settings, never their values.</summary>
    public IReadOnlyList<string> SetupProblems { get; init; } = [];

    public bool BehindTlsProxy { get; init; }
    public IReadOnlyList<IPAddress> ProxyAddresses { get; init; } = [];

    public string Scope => $"api://{ClientId}/{TokenValidation.RequiredScope}";

    /// <summary>The same server with other Microsoft settings, to try them.</summary>
    public ServerConfig With(Guid tenantId, Guid clientId, string? clientSecret, Guid? adminGroupId) => new()
    {
        Name = Name, ConnectionString = ConnectionString, TenantId = tenantId, ClientId = clientId, AdminGroupId = adminGroupId,
        ClientSecret = clientSecret, ClientCertificate = ClientCertificate, SettingsPath = SettingsPath,
        BehindTlsProxy = BehindTlsProxy, ProxyAddresses = ProxyAddresses,
    };

    public static WebApplicationBuilder CreateBuilder()
    {
        try
        {
            // The program folder, not the current directory: commands are run from anywhere.
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
            if (Environment.GetEnvironmentVariable(ConfigFileVariable) is { Length: > 0 } path)
            {
                if (!File.Exists(path))
                    throw new ConfigurationException([$"{ConfigFileVariable}: the file does not exist."]);
                builder.Configuration.AddJsonFile(Path.GetFullPath(path), optional: false, reloadOnChange: false);
                builder.Configuration.AddEnvironmentVariables();   // still win over files
            }
            if (builder.Configuration[SettingsFileKey] is { Length: > 0 } settings)
            {
                builder.Configuration.AddJsonFile(Path.GetFullPath(settings), optional: true, reloadOnChange: false);
                builder.Configuration.AddEnvironmentVariables();
            }
            return builder;
        }
        catch (Exception ex) when (ex is InvalidDataException or UnauthorizedAccessException)
        {
            throw new ConfigurationException(["A configuration file cannot be read, or is not valid JSON."]);
        }
    }

    /// <summary>For the commands, which only need the database.</summary>
    public static string LoadConnectionString()
    {
        var problems = new List<string>();
        var result = ReadConnectionString(CreateBuilder().Configuration, problems);
        return problems.Count == 0 ? result : throw new ConfigurationException(problems);
    }

    public static ServerConfig Load(IConfiguration config)
    {
        var problems = new List<string>();
        var proxies = new List<IPAddress>();
        foreach (var item in config.GetSection("Server:ProxyAddresses").GetChildren())
        {
            if (IPAddress.TryParse(item.Value, out var address)) proxies.Add(address);
            else problems.Add($"{item.Path}: must be an IP address.");
        }

        var behindProxy = false;
        if (config["Server:BehindTlsProxy"] is { Length: > 0 } flag && !bool.TryParse(flag, out behindProxy))
            problems.Add("Server:BehindTlsProxy: must be true or false.");
        if (!behindProxy && HasInsecureAddress(config))
            problems.Add("Plain HTTP is only allowed on localhost. Use an https:// address with a certificate, "
                + "or set Server:BehindTlsProxy to true when a reverse proxy on a trusted network handles TLS.");

        // With a settings page, wrong Microsoft settings are repaired there. The server itself must start for that.
        var settingsPath = config[SettingsFileKey] is { Length: > 0 } file ? Path.GetFullPath(file) : null;
        var entraProblems = settingsPath is null ? problems : [];

        var secret = config["Entra:ClientSecret"] is { Length: > 0 } s ? s : null;
        var certificate = LoadCertificate(config, entraProblems);
        if (secret is null && string.IsNullOrEmpty(config["Entra:CertificatePath"]))
            entraProblems.Add("Entra:CertificatePath or Entra:ClientSecret is required to check group membership.");

        var result = new ServerConfig
        {
            Name = config["Server:Name"] is { Length: > 0 } name ? name : "Conduit",
            ConnectionString = ReadConnectionString(config, problems),
            TenantId = ReadId(config, "Entra:TenantId", entraProblems) ?? Guid.Empty,
            ClientId = ReadId(config, "Entra:ClientId", entraProblems) ?? Guid.Empty,
            AdminGroupId = ReadId(config, "Entra:AdminGroupId", entraProblems, optional: true),
            ClientSecret = secret,
            ClientCertificate = certificate,
            SettingsPath = settingsPath,
            SetupProblems = settingsPath is null ? [] : entraProblems,
            BehindTlsProxy = behindProxy,
            ProxyAddresses = proxies,
        };
        return problems.Count == 0 ? result : throw new ConfigurationException(problems);
    }

    private static Guid? ReadId(IConfiguration config, string key, List<string> problems, bool optional = false)
    {
        var text = config[key];
        if (string.IsNullOrEmpty(text))
        {
            if (!optional) problems.Add($"{key} is required.");
            return null;
        }
        if (Guid.TryParse(text, out var id) && id != Guid.Empty)
            return id;
        problems.Add($"{key}: must be an id like 00000000-0000-0000-0000-000000000001.");
        return null;
    }

    private static string ReadConnectionString(IConfiguration config, List<string> problems)
    {
        const string key = "ConnectionStrings:Conduit";
        var text = config[key];
        if (string.IsNullOrWhiteSpace(text))
        {
            problems.Add($"{key} is required.");
            return "";
        }
        try
        {
            if (string.IsNullOrEmpty(new NpgsqlConnectionStringBuilder(text).Host))
                problems.Add($"{key}: Host is missing.");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            // The exception text can quote a part of the connection string.
            problems.Add($"{key}: is not a valid PostgreSQL connection string.");
        }
        return text;
    }

    private static X509Certificate2? LoadCertificate(IConfiguration config, List<string> problems)
    {
        const string key = "Entra:CertificatePath";
        if (config[key] is not { Length: > 0 } path)
            return null;
        try
        {
            var certificate = config["Entra:CertificateKeyPath"] is { Length: > 0 } keyPath
                ? X509Certificate2.CreateFromPemFile(path, keyPath)
                : X509CertificateLoader.LoadPkcs12FromFile(path, config["Entra:CertificatePassword"]);
            if (!certificate.HasPrivateKey)
                problems.Add($"{key}: the certificate has no private key.");
            else if (certificate.NotAfter < DateTime.Now)
                problems.Add($"{key}: the certificate has expired.");
            return certificate;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            problems.Add($"{key}: the certificate or its key cannot be read ({ex.GetType().Name}).");
            return null;
        }
    }

    /// <summary>Looks at every place Kestrel takes its addresses from. Nothing configured = localhost only.</summary>
    internal static bool HasInsecureAddress(IConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config["http_ports"]))
            return true;   // always listens on all addresses
        var urls = config.GetSection("Kestrel:Endpoints").GetChildren().Select(e => e["Url"])
            .Append(config["urls"])
            .SelectMany(u => (u ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return urls.Any(IsInsecure);

        static bool IsInsecure(string url)
        {
            BindingAddress address;
            try
            {
                address = BindingAddress.Parse(url);
            }
            catch (FormatException)
            {
                return true;
            }
            if (address.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || address.IsUnixPipe)
                return false;
            return !address.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                && !(IPAddress.TryParse(address.Host, out var ip) && IPAddress.IsLoopback(ip));
        }
    }
}
