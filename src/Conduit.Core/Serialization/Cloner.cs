using System.Text.Json;
using Conduit.Core.Model;

namespace Conduit.Core.Serialization;

/// <summary>Deep copies through JSON. Simple and always in sync with the model.</summary>
// TODO(DevPiet): JSON roundtrip for cloning is slow-ish and leaves secret strings on the heap; fine for v1 document sizes.
internal static class Cloner
{
    public static ConnectionDocument Clone(ConnectionDocument doc) =>
        JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(doc, ConduitJsonContext.Default.ConnectionDocument),
            ConduitJsonContext.Default.ConnectionDocument)!;

    public static Folder Clone(Folder folder) =>
        JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(folder, ConduitJsonContext.Default.Folder),
            ConduitJsonContext.Default.Folder)!;

    public static HostEntry Clone(HostEntry host) =>
        JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(host, ConduitJsonContext.Default.HostEntry),
            ConduitJsonContext.Default.HostEntry)!;

    public static Credential Clone(Credential credential) =>
        JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(credential, ConduitJsonContext.Default.Credential),
            ConduitJsonContext.Default.Credential)!;
}
