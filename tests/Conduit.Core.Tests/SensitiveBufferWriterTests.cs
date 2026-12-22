using Conduit.Core.Storage;

namespace Conduit.Core.Tests;

public sealed class SensitiveBufferWriterTests
{
    [Fact]
    public void Grows_keeps_content_and_zeroes_the_old_buffer()
    {
        using var w = new SensitiveBufferWriter(256);
        var first = w.GetMemory(100);
        first.Span[..100].Fill(0xAB);
        w.Advance(100);

        var big = w.GetSpan(10_000);   // forces a new buffer
        Assert.True(big.Length >= 10_000);
        big[..5].Fill(0xCD);
        w.Advance(5);

        Assert.Equal(105, w.WrittenCount);
        Assert.All(w.WrittenSpan[..100].ToArray(), b => Assert.Equal(0xAB, b));
        Assert.All(w.WrittenSpan[100..].ToArray(), b => Assert.Equal(0xCD, b));
        Assert.All(first.ToArray(), b => Assert.Equal(0, b));   // old buffer wiped
    }

    [Fact]
    public void Dispose_zeroes_and_refuses_further_use()
    {
        var w = new SensitiveBufferWriter(256);
        var mem = w.GetMemory(16);
        mem.Span[..16].Fill(0x11);
        w.Advance(16);
        w.Dispose();

        Assert.All(mem.ToArray(), b => Assert.Equal(0, b));
        Assert.Equal(0, w.WrittenCount);
        Assert.Throws<ObjectDisposedException>(() => w.GetSpan());
    }

    [Fact]
    public void Advance_past_the_end_throws()
    {
        using var w = new SensitiveBufferWriter(256);
        var size = w.GetSpan().Length;
        Assert.Throws<InvalidOperationException>(() => w.Advance(size + 1));
    }
}
