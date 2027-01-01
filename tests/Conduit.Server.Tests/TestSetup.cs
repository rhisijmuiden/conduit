using System.Runtime.CompilerServices;
using Conduit.Core.Storage;

namespace Conduit.Server.Tests;

internal static class TestSetup
{
    /// <summary>Low Argon2 cost so the suite stays fast, like the Core tests.</summary>
    [ModuleInitializer]
    internal static void Init() => ConnectionFile.SaveKdf = new KdfParameters(1024, 1, 1);
}
