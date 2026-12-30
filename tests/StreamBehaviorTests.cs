using System.IO.Compression;
using System.Text;
using Xunit;

namespace Trysac.AspnetDecompressionGuard.Tests;

public sealed class StreamBehaviorTests
{
    [Fact]
    public void CountingStreamCountsBytesReadWithByteArray()
    {
        var counting = new CountingStream(new MemoryStream(new byte[] { 1, 2, 3, 4, 5 }));
        var buffer = new byte[3];
        Assert.Equal(3, counting.Read(buffer, 0, 3));
        Assert.Equal(2, counting.Read(buffer, 0, 3));
        Assert.Equal(0, counting.Read(buffer, 0, 3));
        Assert.Equal(5, counting.BytesRead);
        Assert.Equal(new byte[] { 4, 5, 3 }, buffer);
    }

    [Fact]
    public void CountingStreamCountsBytesReadWithSpan()
    {
        var counting = new CountingStream(new MemoryStream(new byte[] { 9, 8, 7 }));
        Span<byte> buffer = stackalloc byte[2];
        Assert.Equal(2, counting.Read(buffer));
        Assert.Equal(1, counting.Read(buffer));
        Assert.Equal(3, counting.BytesRead);
        Assert.Equal(7, buffer[0]);
    }

    [Fact]
    public async Task CountingStreamCountsBytesReadAsync()
    {
        var counting = new CountingStream(new MemoryStream(new byte[] { 1, 2, 3, 4 }));
        var buffer = new byte[4];
        int read = await counting.ReadAsync(buffer.AsMemory(0, 4), CancellationToken.None);
        Assert.Equal(4, read);
        Assert.Equal(4, counting.BytesRead);
    }

    [Fact]
    public void CountingStreamDelegatesCapabilitiesPositionAndWrites()
    {
        var inner = new MemoryStream(new byte[] { 1, 2, 3 }, writable: true);
        var counting = new CountingStream(inner);
        Assert.True(counting.CanRead);
        Assert.True(counting.CanSeek);
        Assert.True(counting.CanWrite);
        Assert.Equal(3, counting.Length);
        Assert.Equal(0, counting.Position);
        counting.Position = 2;
        Assert.Equal(2, inner.Position);
        Assert.Equal(0, counting.Seek(-2, SeekOrigin.Current));
        counting.Flush();
        counting.SetLength(2);
        Assert.Equal(2, inner.Length);
        counting.Write(new byte[] { 42 }, 0, 1);
        Assert.Equal(42, inner.ToArray()[0]);
        Assert.Equal(0, counting.BytesRead);
    }

    [Fact]
    public void CountingStreamArgumentNullThrows()
    {
        Assert.Throws<ArgumentNullException>(() => new CountingStream(null!));
    }

    [Fact]
    public void GuardedStreamReadsDecompressedTextWithSpan()
    {
        var options = new DecompressionGuardOptions();
        var (guarded, _) = CreateGuarded(options, "span text");
        var buffer = new byte[64];
        int total = 0;
        int read;
        while ((read = guarded.Read(buffer.AsSpan(total))) > 0)
        {
            total += read;
        }
        Assert.Equal("span text", Encoding.UTF8.GetString(buffer, 0, total));
    }

    [Fact]
    public async Task GuardedStreamReadsDecompressedTextAsync()
    {
        var options = new DecompressionGuardOptions();
        var (guarded, _) = CreateGuarded(options, "async text");
        using var reader = new StreamReader(guarded);
        Assert.Equal("async text", await reader.ReadToEndAsync(CancellationToken.None));
    }

    [Fact]
    public void GuardedStreamReportsCapabilitiesAndRejectsUnsupportedOperations()
    {
        var (guarded, _) = CreateGuarded(new DecompressionGuardOptions(), "x");
        Assert.True(guarded.CanRead);
        Assert.False(guarded.CanSeek);
        Assert.False(guarded.CanWrite);
        Assert.Throws<NotSupportedException>(() => _ = guarded.Length);
        Assert.Throws<NotSupportedException>(() => _ = guarded.Position);
        Assert.Throws<NotSupportedException>(() => guarded.Position = 0);
        Assert.Throws<NotSupportedException>(() => guarded.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => guarded.SetLength(0));
        Assert.Throws<NotSupportedException>(() => guarded.Write(new byte[1], 0, 1));
        guarded.Flush();
    }

    [Fact]
    public void GuardedStreamSizeLimitAppliesToSpanReads()
    {
        var options = new DecompressionGuardOptions { MaxDecompressedBytes = 10, RatioThresholdBytes = long.MaxValue };
        var (guarded, _) = CreateGuarded(options, new string('a', 1000));
        var buffer = new byte[100];
        var ex = Assert.Throws<DecompressionLimitExceededException>(() =>
        {
            while (guarded.Read(buffer.AsSpan()) > 0)
            {
            }
        });
        Assert.Equal("size", ex.Reason);
    }

    [Fact]
    public async Task GuardedStreamRatioLimitAppliesToAsyncReads()
    {
        var options = new DecompressionGuardOptions { MaxRatio = 2, RatioThresholdBytes = 1 };
        var (guarded, _) = CreateGuarded(options, new string('a', 100_000));
        var buffer = new byte[65_536];
        var ex = await Assert.ThrowsAsync<DecompressionLimitExceededException>(async () =>
        {
            while (await guarded.ReadAsync(buffer.AsMemory(), CancellationToken.None) > 0)
            {
            }
        });
        Assert.Equal("ratio", ex.Reason);
    }

    [Fact]
    public void GuardedStreamRatioNotCheckedWhenNoCompressedBytesRead()
    {
        var options = new DecompressionGuardOptions { MaxRatio = 1, RatioThresholdBytes = 1 };
        var counting = new CountingStream(new MemoryStream());
        var guarded = new GuardedStream(new MemoryStream(new byte[] { 1, 2 }), counting, options);
        var buffer = new byte[2];
        Assert.Equal(2, guarded.Read(buffer, 0, 2));
    }

    [Fact]
    public void GuardedStreamArgumentNullThrows()
    {
        var counting = new CountingStream(new MemoryStream());
        var options = new DecompressionGuardOptions();
        Assert.Throws<ArgumentNullException>(() => new GuardedStream(null!, counting, options));
        Assert.Throws<ArgumentNullException>(() => new GuardedStream(new MemoryStream(), null!, options));
        Assert.Throws<ArgumentNullException>(() => new GuardedStream(new MemoryStream(), counting, null!));
    }

    private static (GuardedStream Guarded, CountingStream Counting) CreateGuarded(DecompressionGuardOptions options, string text)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            var data = Encoding.UTF8.GetBytes(text);
            gzip.Write(data, 0, data.Length);
        }
        var counting = new CountingStream(new MemoryStream(output.ToArray()));
        var decompressed = DecompressionGuardMiddleware.CreateDecompressionStream("gzip", counting);
        return (new GuardedStream(decompressed, counting, options), counting);
    }
}
