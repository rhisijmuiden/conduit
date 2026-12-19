using System.Runtime.CompilerServices;
using Conduit.Core.Storage;

namespace Conduit.Core.Tests;

internal static class TestSetup
{
    /// <summary>Low Argon2 cost so the suite stays fast. Production default is m=65536, t=3, p=2.</summary>
    [ModuleInitializer]
    internal static void Init() => ConnectionFile.SaveKdf = new KdfParameters(1024, 1, 1);
}
