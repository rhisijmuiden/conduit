namespace Conduit.Core.Vnc;

/// <summary>STUB: JuniorPiet implements. Server to page copy loop with acknowledged flow control.</summary>
public sealed class VncPump(Func<ReadOnlyMemory<byte>, Task> deliver, int window = 4 * 1024 * 1024)
{
    /// <summary>Reads until end of stream (returns) or failure (throws). Pauses while <c>window</c> bytes are not acknowledged.</summary>
    public Task RunAsync(Func<Memory<byte>, CancellationToken, ValueTask<int>> read, CancellationToken ct) => throw new NotImplementedException($"{deliver} {window}");

    /// <summary>The page processed this many more bytes. Thread safe; bogus values never raise the window above its size.</summary>
    public void Acknowledge(int bytes) => throw new NotImplementedException($"{deliver} {window}");
}
