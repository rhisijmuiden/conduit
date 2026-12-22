using System.Text.Json.Serialization;

namespace Conduit.Core.Storage;

internal sealed class CdxHeader
{
    [JsonPropertyName("v")] public int Version { get; set; } = 1;
    [JsonPropertyName("kdf")] public string Kdf { get; set; } = "argon2id";
    /// <summary>Argon2 memory in KiB.</summary>
    [JsonPropertyName("m")] public int MemoryKiB { get; set; }
    [JsonPropertyName("t")] public int Iterations { get; set; }
    [JsonPropertyName("p")] public int Parallelism { get; set; }
    [JsonPropertyName("salt")] public string Salt { get; set; } = "";
    [JsonPropertyName("nonce")] public string Nonce { get; set; } = "";
}

/// <summary>Argon2id cost parameters. Memory in KiB.</summary>
internal sealed record KdfParameters(int MemoryKiB, int Iterations, int Parallelism)
{
    public static readonly KdfParameters Default = new(65536, 3, 2);
}

[JsonSerializable(typeof(CdxHeader))]
internal sealed partial class CdxHeaderJsonContext : JsonSerializerContext;
