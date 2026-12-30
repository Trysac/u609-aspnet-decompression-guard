using System.IO.Compression;
using Xunit;

namespace Trysac.AspnetDecompressionGuard.Tests;

public sealed class GuardedStreamTests
{
    [Fact]
    public void SizeLimitStopsEarly()
    {
        var options = new DecompressionGuardOptions { MaxDecompressedBytes = 100, RatioThresholdBytes = long.MaxValue };
        var originalData = new string('a', 1000);
        var compressed = GzipCompress(originalData);
        var compressedStream = new MemoryStream(compressed);
        var counting = new CountingStream(compressedStream);
        var decompressed = DecompressionGuardMiddleware.CreateDecompressionStream("gzip", counting);
        var guarded = new GuardedStream(decompressed, counting, options);
        byte[] buffer = new byte[81920];
        int total = 0;
        try
        {
            while (true)
            {
                int read = guarded.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }
        }
        catch (DecompressionLimitExceededException)
        {
            // Expected
        }
        Assert.True(total <= options.MaxDecompressedBytes + buffer.Length);
        Assert.True(total > options.MaxDecompressedBytes - buffer.Length);
    }

    [Fact]
    public void SizeLimitStopsTenMegabyteBodyWithOneMegabyteLimit()
    {
        const long maxBytes = 1_048_576;
        const int bufferSize = 81_920;
        var options = new DecompressionGuardOptions { MaxDecompressedBytes = maxBytes, RatioThresholdBytes = long.MaxValue };
        var originalData = new byte[10 * 1024 * 1024];
        Array.Fill(originalData, (byte)'a');
        var compressed = GzipCompress(originalData);
        var compressedStream = new MemoryStream(compressed);
        var counting = new CountingStream(compressedStream);
        var decompressed = DecompressionGuardMiddleware.CreateDecompressionStream("gzip", counting);
        var produced = new CountingStream(decompressed);
        var guarded = new GuardedStream(produced, counting, options);
        byte[] buffer = new byte[bufferSize];
        var ex = Assert.Throws<DecompressionLimitExceededException>(() =>
        {
            while (true)
            {
                int read = guarded.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }
            }
        });
        Assert.Equal("size", ex.Reason);
        Assert.Equal(maxBytes, (long)ex.Limit);
        Assert.True(produced.BytesRead <= maxBytes + bufferSize);
        Assert.True(produced.BytesRead > maxBytes);
    }

    [Fact]
    public void RatioLimitStopsEarly()
    {
        var options = new DecompressionGuardOptions { MaxRatio = 10, RatioThresholdBytes = 1 };
        var originalData = new string('a', 1_000_000);
        var compressed = GzipCompress(originalData);
        var compressedStream = new MemoryStream(compressed);
        var counting = new CountingStream(compressedStream);
        var decompressed = DecompressionGuardMiddleware.CreateDecompressionStream("gzip", counting);
        var produced = new CountingStream(decompressed);
        var guarded = new GuardedStream(produced, counting, options);
        byte[] buffer = new byte[81920];
        var ex = Assert.Throws<DecompressionLimitExceededException>(() => guarded.Read(buffer, 0, buffer.Length));
        Assert.Equal("ratio", ex.Reason);
        Assert.Equal(10.0, (double)ex.Limit);
        Assert.True(produced.BytesRead > 0 && produced.BytesRead < originalData.Length);
    }

    [Fact]
    public void SmallBodyBelowThresholdPassesRatioCheck()
    {
        var options = new DecompressionGuardOptions { MaxRatio = 1, RatioThresholdBytes = 100 };
        var originalData = "short";
        var compressed = GzipCompress(originalData);
        var compressedStream = new MemoryStream(compressed);
        var counting = new CountingStream(compressedStream);
        var decompressed = DecompressionGuardMiddleware.CreateDecompressionStream("gzip", counting);
        var guarded = new GuardedStream(decompressed, counting, options);
        using var reader = new StreamReader(guarded);
        string result = reader.ReadToEnd();
        Assert.Equal(originalData, result);
    }

    [Fact]
    public void DefaultThresholdAllowsSmallBodyOfEqualLetters()
    {
        var options = new DecompressionGuardOptions();
        Assert.Equal(100, options.MaxRatio);
        Assert.Equal(65_536, options.RatioThresholdBytes);
        var originalData = new string('a', 10_000);
        var compressed = GzipCompress(originalData);
        var compressedStream = new MemoryStream(compressed);
        var counting = new CountingStream(compressedStream);
        var decompressed = DecompressionGuardMiddleware.CreateDecompressionStream("gzip", counting);
        var guarded = new GuardedStream(decompressed, counting, options);
        using var reader = new StreamReader(guarded);
        string result = reader.ReadToEnd();
        Assert.Equal(originalData, result);
    }

    private static byte[] GzipCompress(string text) => GzipCompress(System.Text.Encoding.UTF8.GetBytes(text));

    private static byte[] GzipCompress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }
}
