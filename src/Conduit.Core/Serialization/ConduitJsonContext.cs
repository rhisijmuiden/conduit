using System.Text.Json.Serialization;
using Conduit.Core.Model;
using Conduit.Core.Remote;

namespace Conduit.Core.Serialization;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ConnectionDocument))]
[JsonSerializable(typeof(Folder))]
[JsonSerializable(typeof(HostEntry))]
[JsonSerializable(typeof(Credential))]
[JsonSerializable(typeof(RemoteConnections))]
[JsonSerializable(typeof(ServerInfo))]
internal sealed partial class ConduitJsonContext : JsonSerializerContext;
