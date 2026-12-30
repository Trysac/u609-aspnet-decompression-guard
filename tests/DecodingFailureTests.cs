using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Trysac.AspnetDecompressionGuard.Tests;

public sealed class DecodingFailureTests
{
    // zlib stream (RFC 1950) of "hello", produced by an independent implementation (Python zlib).
    private static readonly byte[] ZlibHello = Convert.FromHexString("789ccb48cdc9c90700062c0215");

    [Fact]
    public async Task DeflateIsDecodedAsZlib()
    {
        using var server = CreateServer(EchoAsync);

        using var response = await SendAsync(server, "deflate", ZlibHello);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("hello", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    [InlineData("deflate")]
    public async Task CorruptBodyIsBadRequest(string encoding)
    {
        using var server = CreateServer(EchoAsync);

        using var response = await SendAsync(server, encoding, Enumerable.Repeat((byte)0xFF, 64).ToArray());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task InvalidDataFromTheEndpointIsNotReportedAsCorruptBody()
    {
        using var server = CreateServer(_ => throw new InvalidDataException("endpoint failure"));

        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => SendAsync(server, "gzip", Compress("gzip", "x"u8.ToArray())));

        Assert.Equal("endpoint failure", ex.Message);
    }

    [Fact]
    public async Task FailureOfTheRequestBodyIsNotReportedAsCorruptBody()
    {
        var source = new CountingStream(new FailingStream());
        await using var guarded = new GuardedStream(new GZipStream(source, CompressionMode.Decompress), source, new DecompressionGuardOptions());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => guarded.CopyToAsync(Stream.Null));

        Assert.Equal("source failure", ex.Message);
    }

    [Fact]
    public async Task RejectionReplacesHeadersOfTheAbandonedResponse()
    {
        using var server = CreateServer(async context =>
        {
            context.Response.ContentLength = 5;
            context.Response.Headers.ETag = "\"v1\"";
            await EchoAsync(context);
        });

        using var response = await SendAsync(server, "gzip", [1, 2, 3, 4]);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.ETag);
        Assert.Contains("Corrupt compressed body", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task IntermediateLayerIsLimited()
    {
        // The inner gzip body is followed by unrelated bytes, so only the intermediate layer is large.
        byte[] inner = Compress("gzip", "small"u8.ToArray());
        byte[] padded = Noise(64 * 1024);
        inner.CopyTo(padded, 0);
        var source = new CountingStream(new MemoryStream(Compress("gzip", padded)));
        var options = new DecompressionGuardOptions { MaxDecompressedBytes = 1024, MaxRatio = 1e9 };
        await using var intermediate = new GuardedStream(new GZipStream(source, CompressionMode.Decompress), source, options);
        await using var outer = new GuardedStream(new GZipStream(intermediate, CompressionMode.Decompress), source, options);

        var ex = await Assert.ThrowsAsync<DecompressionLimitExceededException>(() => outer.CopyToAsync(Stream.Null));

        Assert.Equal("size", ex.Reason);
    }

    [Fact]
    public async Task OriginalBodyIsRestoredAndDecoderDisposed()
    {
        Stream? before = null;
        Stream? during = null;
        Stream? after = null;
        using var server = CreateServer(
            context =>
            {
                during = context.Request.Body;
                return Task.CompletedTask;
            },
            async (context, next) =>
            {
                before = context.Request.Body;
                await next(context);
                after = context.Request.Body;
            });

        using var response = await SendAsync(server, "gzip", Compress("gzip", "x"u8.ToArray()));

        Assert.Same(before, after);
        Assert.IsType<GuardedStream>(during);
        Assert.False(during.CanRead);
    }

    [Fact]
    public async Task ArrayReadAsyncNeverReadsTheSourceSynchronously()
    {
        var source = new CountingStream(new AsyncOnlyStream(Compress("gzip", "hello"u8.ToArray())));
        await using var guarded = new GuardedStream(new GZipStream(source, CompressionMode.Decompress), source, new DecompressionGuardOptions());
        byte[] buffer = new byte[16];

        Func<byte[], int, int, CancellationToken, Task<int>> readArray = guarded.ReadAsync;

        int read = await readArray(buffer, 0, buffer.Length, CancellationToken.None);

        Assert.Equal("hello", Encoding.UTF8.GetString(buffer, 0, read));
    }

    [Fact]
    public void ReadsStopOneBytePastTheLimitAndKeepFailing()
    {
        var source = new CountingStream(new MemoryStream(Compress("gzip", new byte[100_000])));
        var produced = new CountingStream(new GZipStream(source, CompressionMode.Decompress));
        var options = new DecompressionGuardOptions { MaxDecompressedBytes = 1000, MaxRatio = 1e9 };
        using var guarded = new GuardedStream(produced, source, options);
        byte[] buffer = new byte[200_000];

        Assert.Throws<DecompressionLimitExceededException>(() => guarded.CopyTo(Stream.Null));
        Assert.Throws<DecompressionLimitExceededException>(() => guarded.Read(buffer));

        Assert.Equal(1001, produced.BytesRead);
    }

    [Theory]
    [InlineData(0L, 100.0, 0L, 1)]
    [InlineData(1L, 0.0, 0L, 1)]
    [InlineData(1L, double.NaN, 0L, 1)]
    [InlineData(1L, 100.0, -1L, 1)]
    [InlineData(1L, 100.0, 0L, 0)]
    public void InvalidOptionsAreRejected(long maxBytes, double maxRatio, long threshold, int maxEncodings)
    {
        var options = new DecompressionGuardOptions
        {
            MaxDecompressedBytes = maxBytes,
            MaxRatio = maxRatio,
            RatioThresholdBytes = threshold,
            MaxEncodings = maxEncodings,
        };

        Assert.Throws<ArgumentOutOfRangeException>(options.Validate);
    }

    private static async Task EchoAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body);
        await context.Response.WriteAsync(await reader.ReadToEndAsync());
    }

    private static byte[] Noise(int length)
    {
        byte[] data = new byte[length];
        uint state = 2463534242;
        for (int i = 0; i < length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            data[i] = (byte)state;
        }

        return data;
    }

    private static byte[] Compress(string encoding, byte[] data)
    {
        using var output = new MemoryStream();
        using (Stream compressor = encoding switch
        {
            "gzip" => new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "br" => new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true),
            _ => new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true),
        })
        {
            compressor.Write(data);
        }

        return output.ToArray();
    }

    private static async Task<HttpResponseMessage> SendAsync(TestServer server, string encoding, byte[] body)
    {
        using var client = server.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/") { Content = new ByteArrayContent(body) };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", encoding);
        return await client.SendAsync(request);
    }

    private static TestServer CreateServer(RequestDelegate handler, Func<HttpContext, RequestDelegate, Task>? outer = null)
    {
        var host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.Configure((IApplicationBuilder app) =>
                {
                    if (outer != null)
                    {
                        app.Use(outer);
                    }

                    app.UseDecompressionGuard();
                    app.Run(handler);
                });
            })
            .Start();
        return host.GetTestServer();
    }

    private class AsyncOnlyStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("synchronous read");

        public override int Read(Span<byte> buffer) => throw new NotSupportedException("synchronous read");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = (int)Math.Min(buffer.Length, Length - Position);
            ToArray().AsSpan((int)Position, count).CopyTo(buffer.Span);
            Position += count;
            return ValueTask.FromResult(count);
        }
    }

    private sealed class FailingStream() : AsyncOnlyStream([])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("source failure");
    }
}
