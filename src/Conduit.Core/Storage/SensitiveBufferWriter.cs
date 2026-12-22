using System.Buffers;
using System.Security.Cryptography;

namespace Conduit.Core.Storage;

/// <summary>
/// <see cref="IBufferWriter{T}"/> for plaintext that contains secrets. Buffers are pinned (the GC never leaves
/// moved copies behind), every buffer is zeroed before it is dropped when growing, and the last one on Dispose.
/// Unlike <c>JsonSerializer.SerializeToUtf8Bytes</c>, nothing goes through <see cref="ArrayPool{T}.Shared"/>,
/// whose rented arrays are handed back without clearing.
/// </summary>
internal sealed class SensitiveBufferWriter : IBufferWriter<byte>, IDisposable
{
    private byte[] _buffer;
    private int _written;

    public SensitiveBufferWriter(int initialCapacity = 64 * 1024) =>
        _buffer = GC.AllocateUninitializedArray<byte>(Math.Max(initialCapacity, 256), pinned: true);

    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);

    public int WrittenCount => _written;

    public void Advance(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (_written + count > _buffer.Length)
            throw new InvalidOperationException("Advanced past the end of the buffer.");
        _written += count;
    }

    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsMemory(_written);
    }

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        Ensure(sizeHint);
        return _buffer.AsSpan(_written);
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_buffer);
        _buffer = [];
        _written = 0;
    }

    private void Ensure(int sizeHint)
    {
        ObjectDisposedException.ThrowIf(_buffer.Length == 0, this);
        var needed = Math.Max(sizeHint, 1);
        if (_buffer.Length - _written >= needed)
            return;

        var newSize = (int)Math.Min(Array.MaxLength, Math.Max((long)_buffer.Length * 2, (long)_written + needed));
        if (newSize - _written < needed)
            throw new OutOfMemoryException("Document too large.");
        var bigger = GC.AllocateUninitializedArray<byte>(newSize, pinned: true);
        _buffer.AsSpan(0, _written).CopyTo(bigger);
        CryptographicOperations.ZeroMemory(_buffer);
        _buffer = bigger;
    }
}
