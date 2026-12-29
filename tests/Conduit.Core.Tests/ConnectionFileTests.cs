using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Conduit.Core.Model;
using Conduit.Core.Storage;

namespace Conduit.Core.Tests;

public sealed class ConnectionFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("conduit-tests-").FullName;
    private string PathOf(string name) => Path.Combine(_dir, name);
    private static ReadOnlyMemory<char> Pw(string s) => s.AsMemory();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Roundtrip_keeps_everything()
    {
        var s = new Sample();
        var path = PathOf("a.cdx");
        await ConnectionFile.SaveAsync(path, s.Doc, Pw("master"), Ct);
        var loaded = await ConnectionFile.LoadAsync(path, Pw("master"), Ct);

        Assert.Equal(s.Doc.DocumentId, loaded.DocumentId);
        Assert.Equal(3, loaded.Vault.Count);
        Assert.Equal("s3cret!", loaded.FindVaultCredential(s.AdmAcme.Id)!.Password);
        var web = loaded.FindHost(s.Web01.Id)!;
        Assert.Equal(CredentialMode.Custom, web.Credentials.Mode);
        Assert.Equal("inline-pw", web.Credentials.Inline!.Password);
        Assert.Equal(Protocol.Ssh, loaded.FindHost(s.Lnx01.Id)!.Protocol);
        Assert.Equal("gw.acme.local", loaded.FindFolder(s.Acme.Id)!.Gateway.Host);
        Assert.Equal(3390, loaded.FindHost(s.App01.Id)!.Port);
    }

    [Fact]
    public async Task Edits_and_a_wiped_password_during_a_save_do_not_reach_the_file()
    {
        var s = new Sample();
        var path = PathOf("a.cdx");
        var password = "master".ToCharArray();
        var name = s.Dc01.Name;

        var saving = ConnectionFile.SaveAsync(path, s.Doc, password, Ct);
        Array.Clear(password);
        s.Dc01.Name = "edited later";
        await saving;

        var loaded = await ConnectionFile.LoadAsync(path, Pw("master"), Ct);
        Assert.Equal(name, loaded.FindHost(s.Dc01.Id)!.Name);
    }

    [Fact]
    public async Task File_is_not_plaintext()
    {
        var s = new Sample();
        var path = PathOf("a.cdx");
        await ConnectionFile.SaveAsync(path, s.Doc, Pw("master"), Ct);
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        Assert.Equal("CDX1"u8.ToArray(), bytes[..4]);
        Assert.DoesNotContain("s3cret!", Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("dc01", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Wrong_password_throws()
    {
        var path = PathOf("a.cdx");
        await ConnectionFile.SaveAsync(path, new Sample().Doc, Pw("master"), Ct);
        await Assert.ThrowsAsync<WrongPasswordException>(() => ConnectionFile.LoadAsync(path, Pw("nope"), Ct));
    }

    [Fact]
    public async Task Tampered_ciphertext_throws_WrongPassword()
    {
        // AES-GCM cannot tell a wrong key from modified ciphertext; both are WrongPasswordException.
        var path = PathOf("a.cdx");
        await ConnectionFile.SaveAsync(path, new Sample().Doc, Pw("master"), Ct);
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        bytes[^20] ^= 0x01;
        await File.WriteAllBytesAsync(path, bytes, Ct);
        await Assert.ThrowsAsync<WrongPasswordException>(() => ConnectionFile.LoadAsync(path, Pw("master"), Ct));
    }

    [Fact]
    public async Task Structural_damage_throws_Corrupt()
    {
        var path = PathOf("a.cdx");
        await ConnectionFile.SaveAsync(path, new Sample().Doc, Pw("master"), Ct);
        var good = await File.ReadAllBytesAsync(path, Ct);

        var badMagic = (byte[])good.Clone();
        badMagic[0] = (byte)'X';
        await File.WriteAllBytesAsync(path, badMagic, Ct);
        await Assert.ThrowsAsync<CorruptFileException>(() => ConnectionFile.LoadAsync(path, Pw("master"), Ct));

        await File.WriteAllBytesAsync(path, good[..10], Ct);
        await Assert.ThrowsAsync<CorruptFileException>(() => ConnectionFile.LoadAsync(path, Pw("master"), Ct));

        var badHeader = (byte[])good.Clone();
        badHeader[8] = (byte)'#';   // first byte of header JSON
        await File.WriteAllBytesAsync(path, badHeader, Ct);
        await Assert.ThrowsAsync<CorruptFileException>(() => ConnectionFile.LoadAsync(path, Pw("master"), Ct));
    }

    /// <summary>A file with a hand-written header (no valid ciphertext): enough to test header checks.</summary>
    private static byte[] FileWithHeader(long m, long t, long p)
    {
        var header = Encoding.UTF8.GetBytes(
            $"{{\"v\":1,\"kdf\":\"argon2id\",\"m\":{m},\"t\":{t},\"p\":{p}," +
            $"\"salt\":\"{Convert.ToBase64String(new byte[16])}\",\"nonce\":\"{Convert.ToBase64String(new byte[12])}\"}}");
        var file = new byte[8 + header.Length + 64];
        "CDX1"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4, 4), (uint)header.Length);
        header.CopyTo(file, 8);
        return file;
    }

    [Theory]
    [InlineData(4L * 1024 * 1024, 3, 2)]        // 4 GiB memory (old cap)
    [InlineData(65536, 100, 2)]                 // 100 passes (old cap)
    [InlineData(65536, 3, 64)]                  // 64 lanes (old cap)
    [InlineData(1024 * 1024 + 1, 1, 1)]         // just over 1 GiB
    [InlineData(1024 * 1024, 3, 1)]             // 1 GiB x 3 passes: over the work cap
    [InlineData(65536, 11, 1)]
    [InlineData(65536, 3, 17)]
    [InlineData(65536, 0, 1)]
    [InlineData(4, 1, 1)]                       // below 8 KiB per lane
    public void Hostile_kdf_params_are_rejected_before_hashing(long m, long t, long p)
    {
        // A shared file is untrusted input and the KDF runs before the password is checked (SecPiet).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<CorruptFileException>(() => ConnectionFile.Decrypt(FileWithHeader(m, t, p), Pw("pw")));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), "header must be rejected without running Argon2");
    }

    [Fact]
    public void Kdf_caps_leave_room_above_the_default()
    {
        var d = KdfParameters.Default;
        Assert.True((long)d.MemoryKiB * d.Iterations * 10 <= ConnectionFile.MaxWorkKiB);
        Assert.True(d.MemoryKiB <= ConnectionFile.MaxMemoryKiB);
        Assert.True(d.Iterations <= ConnectionFile.MaxIterations && d.Parallelism <= ConnectionFile.MaxParallelism);
    }

    [Fact]
    public async Task Oversized_file_is_rejected_without_reading_it()
    {
        var path = PathOf("huge.cdx");
        await using (var fs = new FileStream(path, FileMode.Create))
        {
            await fs.WriteAsync(FileWithHeader(65536, 3, 2), Ct);
            fs.SetLength(ConnectionFile.MaxFileLength + 1);   // sparse where supported
        }
        await Assert.ThrowsAsync<CorruptFileException>(() => ConnectionFile.LoadAsync(path, Pw("master"), Ct));
    }

    [Fact]
    public async Task Header_kdf_params_are_honoured()
    {
        var path = PathOf("a.cdx");
        var custom = new KdfParameters(2048, 2, 1);
        Assert.NotEqual(ConnectionFile.SaveKdf, custom);
        await ConnectionFile.SaveAsync(path, new Sample().Doc, Pw("master"), custom, Ct);

        var bytes = await File.ReadAllBytesAsync(path, Ct);
        var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4));
        using var header = JsonDocument.Parse(bytes.AsMemory(8, len));
        Assert.Equal(1, header.RootElement.GetProperty("v").GetInt32());
        Assert.Equal("argon2id", header.RootElement.GetProperty("kdf").GetString());
        Assert.Equal(2048, header.RootElement.GetProperty("m").GetInt32());
        Assert.Equal(2, header.RootElement.GetProperty("t").GetInt32());
        Assert.Equal(1, header.RootElement.GetProperty("p").GetInt32());
        Assert.Equal(16, Convert.FromBase64String(header.RootElement.GetProperty("salt").GetString()!).Length);
        Assert.Equal(12, Convert.FromBase64String(header.RootElement.GetProperty("nonce").GetString()!).Length);

        // Load derives with the header's params, not SaveKdf; otherwise this would fail.
        var loaded = await ConnectionFile.LoadAsync(path, Pw("master"), Ct);
        Assert.Equal(3, loaded.Vault.Count);
    }

    [Fact]
    public async Task Save_is_atomic_and_keeps_bak()
    {
        var path = PathOf("a.cdx");
        var first = new Sample().Doc;
        await ConnectionFile.SaveAsync(path, first, Pw("master"), Ct);
        Assert.False(File.Exists(path + ".bak"));

        var second = new Sample().Doc;
        await ConnectionFile.SaveAsync(path, second, Pw("master"), Ct);

        Assert.True(File.Exists(path + ".bak"));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Equal(first.DocumentId, (await ConnectionFile.LoadAsync(path + ".bak", Pw("master"), Ct)).DocumentId);
        Assert.Equal(second.DocumentId, (await ConnectionFile.LoadAsync(path, Pw("master"), Ct)).DocumentId);
    }

    [Fact]
    public async Task ChangePassword_works()
    {
        var path = PathOf("a.cdx");
        var doc = new Sample().Doc;
        await ConnectionFile.SaveAsync(path, doc, Pw("old"), Ct);
        await ConnectionFile.ChangePasswordAsync(path, Pw("old"), Pw("new"), Ct);

        Assert.Equal(doc.DocumentId, (await ConnectionFile.LoadAsync(path, Pw("new"), Ct)).DocumentId);
        await Assert.ThrowsAsync<WrongPasswordException>(() => ConnectionFile.LoadAsync(path, Pw("old"), Ct));
        await Assert.ThrowsAsync<WrongPasswordException>(() => ConnectionFile.ChangePasswordAsync(path, Pw("wrong"), Pw("x"), Ct));
    }

    [Fact]
    public async Task ChangePassword_removes_the_backup_with_the_old_password()
    {
        var path = PathOf("a.cdx");
        await ConnectionFile.SaveAsync(path, new Sample().Doc, Pw("old"), Ct);
        await ConnectionFile.SaveAsync(path, new Sample().Doc, Pw("old"), Ct);
        Assert.True(File.Exists(ConnectionFile.BackupPath(path)));

        await ConnectionFile.ChangePasswordAsync(path, Pw("old"), Pw("new"), Ct);

        Assert.False(File.Exists(ConnectionFile.BackupPath(path)));
        Assert.False(File.Exists(path + ".tmp"));
        await ConnectionFile.LoadAsync(path, Pw("new"), Ct);
    }

    [Fact]
    public void DeleteBackup_without_backup_is_a_no_op()
    {
        ConnectionFile.DeleteBackup(PathOf("none.cdx"));
        Assert.Equal(PathOf("none.cdx") + ".bak", ConnectionFile.BackupPath(PathOf("none.cdx")));
    }

    [Fact]
    public void Plaintext_is_the_same_json_as_the_serializer_writes()
    {
        // Small and large documents: the large one outgrows the serialization buffer's initial size.
        var small = ModelFiller.Fill<ConnectionDocument>();
        var large = ModelFiller.Fill<ConnectionDocument>();
        for (var i = 0; i < 3000; i++)
            large.Root.Hosts.Add(new HostEntry { Name = $"h{i}", Address = $"h{i}.example", Notes = "ünïcödé \"quoted\" <tag>" });

        foreach (var doc in new[] { small, large, small })
        {
            var kdf = new KdfParameters(64, 1, 1);
            var loaded = ConnectionFile.Decrypt(ConnectionFile.Encrypt(doc, Pw("pw"), kdf), Pw("pw"));
            Assert.Equal(
                JsonSerializer.SerializeToUtf8Bytes(doc, Conduit.Core.Serialization.ConduitJsonContext.Default.ConnectionDocument),
                JsonSerializer.SerializeToUtf8Bytes(loaded, Conduit.Core.Serialization.ConduitJsonContext.Default.ConnectionDocument));
        }
    }

    [Fact]
    public async Task Empty_password_is_rejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => ConnectionFile.SaveAsync(PathOf("a.cdx"), new Sample().Doc, ReadOnlyMemory<char>.Empty, Ct));
    }
}

public class KdfDefaultsTests
{
    [Fact]
    public void Production_defaults_match_contract() =>
        Assert.Equal(new KdfParameters(65536, 3, 2), KdfParameters.Default);
}
