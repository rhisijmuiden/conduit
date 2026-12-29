using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;

namespace Conduit.Server.Tests;

public class ServerConfigTests
{
    internal static readonly Guid Tenant = Guid.Parse("11111111-1111-4111-8111-111111111111");
    internal static readonly Guid Client = Guid.Parse("22222222-2222-4222-8222-222222222222");
    internal static readonly Guid AdminGroup = Guid.Parse("33333333-3333-4333-8333-333333333333");

    internal static Dictionary<string, string?> Valid() => new()
    {
        ["Server:Name"] = "Acme",
        ["ConnectionStrings:Conduit"] = "Host=127.0.0.1;Username=conduit;Password=s3cret-db",
        ["Entra:TenantId"] = Tenant.ToString(),
        ["Entra:ClientId"] = Client.ToString(),
        ["Entra:ClientSecret"] = "s3cret-app",
        ["Entra:AdminGroupId"] = AdminGroup.ToString(),
    };

    private static ServerConfig Load(Dictionary<string, string?> values) =>
        ServerConfig.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public void Valid_settings_are_read()
    {
        var config = Load(Valid());
        Assert.Equal("Acme", config.Name);
        Assert.Equal(AdminGroup, config.AdminGroupId);
        Assert.Equal($"api://{Client}/access_as_user", config.Scope);
    }

    [Fact]
    public void All_problems_are_named_at_once()
    {
        var ex = Assert.Throws<ConfigurationException>(() => Load([]));
        foreach (var key in new[] { "ConnectionStrings:Conduit", "Entra:TenantId", "Entra:ClientId", "Entra:ClientSecret" })
            Assert.Contains(key, ex.Message);
        Assert.DoesNotContain("AdminGroupId", ex.Message);
    }

    [Theory]
    [InlineData("Entra:TenantId", "common")]
    [InlineData("Entra:AdminGroupId", "s3cret-pasted")]
    [InlineData("ConnectionStrings:Conduit", "Host=x;s3cret-key=1")]
    [InlineData("ConnectionStrings:Conduit", "s3cret-only")]
    [InlineData("ConnectionStrings:Conduit", "Username=conduit;Password=s3cret-db")]
    [InlineData("Entra:CertificatePath", "/does/not/exist-s3cret.pfx")]
    [InlineData("Server:BehindTlsProxy", "s3cret")]
    [InlineData("Server:ProxyAddresses:0", "s3cret")]
    public void A_wrong_value_is_refused_without_printing_it(string key, string value)
    {
        var values = Valid();
        values[key] = value;
        var ex = Assert.Throws<ConfigurationException>(() => Load(values));
        Assert.Contains(key, ex.Message);
        Assert.DoesNotContain("s3cret", ex.ToString());
    }

    [Theory]
    [InlineData("urls", "http://0.0.0.0:80", false)]
    [InlineData("urls", "http://*:80", false)]
    [InlineData("urls", "http://conduit.example.com", false)]
    [InlineData("urls", "https://*:443;http://*:80", false)]
    [InlineData("http_ports", "8080", false)]
    [InlineData("Kestrel:Endpoints:Web:Url", "http://192.0.2.10:80", false)]
    [InlineData("Kestrel:Endpoints:Web:Url", "https://*:443", true)]
    [InlineData("urls", "http://localhost:5080", true)]
    [InlineData("urls", "http://127.0.0.1:5080;http://[::1]:5080", true)]
    public void Plain_http_is_for_this_machine_only(string key, string value, bool ok)
    {
        var values = Valid();
        values[key] = value;
        if (ok)
        {
            Load(values);
            return;
        }
        Assert.Contains("Plain HTTP", Assert.Throws<ConfigurationException>(() => Load(values)).Message);
        values["Server:BehindTlsProxy"] = "true";
        Assert.True(Load(values).BehindTlsProxy);
    }

    [Fact]
    public void A_certificate_can_replace_the_client_secret()
    {
        var folder = Directory.CreateTempSubdirectory("conduit-test-");
        try
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=conduit.example.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(1));
            using var expired = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
            var values = Valid();
            values.Remove("Entra:ClientSecret");

            values["Entra:CertificatePath"] = Path.Combine(folder.FullName, "app.pem");
            values["Entra:CertificateKeyPath"] = Path.Combine(folder.FullName, "app.key");
            File.WriteAllText(values["Entra:CertificatePath"]!, certificate.ExportCertificatePem());
            File.WriteAllText(values["Entra:CertificateKeyPath"]!, key.ExportPkcs8PrivateKeyPem());
            Assert.True(Load(values).ClientCertificate!.HasPrivateKey);

            File.WriteAllText(values["Entra:CertificatePath"]!, expired.ExportCertificatePem());
            Assert.Contains("expired", Assert.Throws<ConfigurationException>(() => Load(values)).Message);

            values.Remove("Entra:CertificateKeyPath");
            values["Entra:CertificatePath"] = Path.Combine(folder.FullName, "app.pfx");
            values["Entra:CertificatePassword"] = "s3cret-pfx";
            File.WriteAllBytes(values["Entra:CertificatePath"]!, certificate.Export(X509ContentType.Pkcs12, "s3cret-pfx"));
            Assert.True(Load(values).ClientCertificate!.HasPrivateKey);

            values["Entra:CertificatePassword"] = "s3cret-wrong";
            Assert.DoesNotContain("s3cret", Assert.Throws<ConfigurationException>(() => Load(values)).ToString());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
