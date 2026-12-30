using System.Diagnostics.Metrics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Trysac.AspnetDecompressionGuard.Tests;

public sealed class DecompressionGuardMiddlewareTests
{
    private static readonly byte[] LargeText = Encoding.UTF8.GetBytes(new string('a', 10 * 1024 * 1024)); // 10 MB

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    [InlineData("deflate")]
    public async Task DecodesSupportedEncodings(string encoding)
    {
        byte[] compressed = Compress(encoding, "Hello, World!");
        using var server = CreateServer();
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", encoding);
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("Hello, World!", body);
    }

    [Fact]
    public async Task DecodesZstdWhenAvailable()
    {
        if (Type.GetType("System.IO.Compression.ZstandardStream, System.IO.Compression", throwOnError: false) == null)
        {
            return; // Skip, not supported on this platform
        }

        byte[] compressed = Compress("zstd", "Hello, World!");
        using var server = CreateServer();
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "zstd");
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("Hello, World!", body);
    }

    [Fact]
    public async Task RejectsWhenDecompressedTooLarge()
    {
        var options = new DecompressionGuardOptions { MaxDecompressedBytes = 1_048_576, RatioThresholdBytes = long.MaxValue };
        byte[] compressed = Compress("gzip", LargeText);
        using var server = CreateServer(options);
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var (problem, body) = await ReadProblemDetails(response);
        Assert.Equal(413, problem.GetProperty("status").GetInt32());
        Assert.Equal("Decompressed body too large", problem.GetProperty("title").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("type").GetString()));
        Assert.Equal(1_048_576, problem.GetProperty("limit").GetInt64());
        Assert.DoesNotContain("aaaa", body);
    }

    [Fact]
    public async Task RejectsWhenRatioTooHigh()
    {
        var options = new DecompressionGuardOptions { MaxRatio = 1, RatioThresholdBytes = 1 };
        byte[] compressed = Compress("gzip", new string('a', 1000));
        using var server = CreateServer(options);
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var (problem, _) = await ReadProblemDetails(response);
        Assert.Equal(413, problem.GetProperty("status").GetInt32());
        Assert.Equal("Decompression ratio too high", problem.GetProperty("title").GetString());
        Assert.Equal(1.0, problem.GetProperty("limit").GetDouble());
    }

    [Fact]
    public async Task RejectsWhenRatioTooHighWithDefaultOptions()
    {
        using var server = CreateServer();
        var client = server.CreateClient();
        byte[] compressed = Compress("gzip", new string('a', 1_000_000));
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var (problem, _) = await ReadProblemDetails(response);
        Assert.Equal(413, problem.GetProperty("status").GetInt32());
        Assert.Equal("Decompression ratio too high", problem.GetProperty("title").GetString());
        Assert.Equal(100.0, problem.GetProperty("limit").GetDouble());
    }

    [Fact]
    public async Task SmallBodyOfEqualLettersPassesWithDefaultRatioThreshold()
    {
        using var server = CreateServer();
        var client = server.CreateClient();
        var text = new string('a', 10_000);
        byte[] compressed = Compress("gzip", text);
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(text, body);
    }

    [Fact(DisplayName = "Content-Encoding: gzip, gzip gives 415 with default MaxEncodings")]
    public async Task RejectsMultipleEncodings()
    {
        // Content-Encoding: gzip, gzip must be rejected with 415 when MaxEncodings is 1 (the default).
        using var server = CreateServer();
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new StringContent("test")
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip, gzip");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        var (problem, _) = await ReadProblemDetails(response);
        Assert.Equal("Too many content encodings", problem.GetProperty("title").GetString());
        Assert.Equal(415, problem.GetProperty("status").GetInt32());
        Assert.Equal(1, problem.GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task RejectsUnknownEncoding()
    {
        using var server = CreateServer();
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new StringContent("test")
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "snappy");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        var (problem, _) = await ReadProblemDetails(response);
        Assert.Equal("Unsupported content encoding", problem.GetProperty("title").GetString());
        Assert.Equal(415, problem.GetProperty("status").GetInt32());
        Assert.True(problem.TryGetProperty("limit", out _));
        Assert.True(response.Headers.Contains("Accept-Encoding"));
        var acceptEncoding = response.Headers.GetValues("Accept-Encoding").First();
        Assert.Contains("gzip", acceptEncoding);
        Assert.Contains("br", acceptEncoding);
        Assert.Contains("deflate", acceptEncoding);
        if (Type.GetType("System.IO.Compression.ZstandardStream, System.IO.Compression", throwOnError: false) != null)
        {
            Assert.Contains("zstd", acceptEncoding);
        }
    }

    [Fact]
    public async Task RejectsCorruptGzip()
    {
        using var server = CreateServer();
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new ByteArrayContent(new byte[] { 1, 2, 3, 4 })
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEqual(500, (int)response.StatusCode);
        var (problem, _) = await ReadProblemDetails(response);
        Assert.Equal("Corrupt compressed body", problem.GetProperty("title").GetString());
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task PassesWithoutContentEncoding()
    {
        using var server = CreateServer();
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new StringContent("test")
        };
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("test", body);
    }

    [Fact]
    public async Task PassesWithoutContentEncodingWithSameBodyStreamInstance()
    {
        using var server = CreateServer();
        var client = server.CreateClient();
        var response = await client.PostAsync("/body-identity", new StringContent("test"));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("same-stream", body);
    }

    [Fact]
    public async Task RemovesHeadersAfterDecoding()
    {
        using var server = CreateServer();
        var client = server.CreateClient();
        byte[] compressed = Compress("gzip", "test");
        var request = new HttpRequestMessage(HttpMethod.Post, "/check-headers")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");
        request.Content.Headers.ContentLength = compressed.Length;
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal("headers-removed", body);
    }

    [Fact]
    public async Task MetricsCounterIncrementedOnRejection()
    {
        using var server = CreateServer(new DecompressionGuardOptions { MaxDecompressedBytes = 1, RatioThresholdBytes = long.MaxValue });
        var client = server.CreateClient();
        using var listener = new MeterListener();
        var recorded = false;
        string? reason = null;
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "decompression_guard" && instrument.Name == "decompression_guard.rejected")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
        {
            if (instrument.Name == "decompression_guard.rejected")
            {
                recorded = true;
                foreach (var tag in tags)
                {
                    if (tag.Key == "reason")
                    {
                        reason = tag.Value?.ToString();
                    }
                }
            }
        });
        listener.Start();

        byte[] compressed = Compress("gzip", "test");
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);

        listener.Dispose();
        Assert.True(recorded);
        Assert.Equal("size", reason);
    }

    [Theory]
    [InlineData("gzip, gzip", "text", 415, "too_many_encodings")]
    [InlineData("snappy", "text", 415, "unsupported_encoding")]
    [InlineData("gzip", "corrupt", 400, "corrupt_body")]
    public async Task MetricsCounterIncrementedForEveryRejection(string encoding, string bodyKind, int expectedStatus, string expectedReason)
    {
        using var server = CreateServer();
        var client = server.CreateClient();
        using var listener = new MeterListener();
        var recorded = false;
        string? reason = null;
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == "decompression_guard" && instrument.Name == "decompression_guard.rejected")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, state) =>
        {
            if (instrument.Name == "decompression_guard.rejected")
            {
                recorded = true;
                foreach (var tag in tags)
                {
                    if (tag.Key == "reason")
                    {
                        reason = tag.Value?.ToString();
                    }
                }
            }
        });
        listener.Start();

        HttpContent content = bodyKind == "corrupt"
            ? new ByteArrayContent(new byte[] { 1, 2, 3, 4 })
            : new StringContent("test");
        var request = new HttpRequestMessage(HttpMethod.Post, "/echo")
        {
            Content = content
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", encoding);
        var response = await client.SendAsync(request);

        listener.Dispose();
        Assert.Equal(expectedStatus, (int)response.StatusCode);
        Assert.True(recorded);
        Assert.Equal(expectedReason, reason);
    }

    private static TestServer CreateServer(DecompressionGuardOptions? options = null)
    {
        var builder = Host.CreateDefaultBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder.UseTestServer();
                webBuilder.ConfigureServices(services =>
                {
                    services.AddLogging();
                    services.AddRouting();
                });
                webBuilder.Configure(app =>
                {
                    app.Use(async (context, next) =>
                    {
                        context.Items["original-body"] = context.Request.Body;
                        await next(context);
                    });

                    if (options != null)
                    {
                        app.UseDecompressionGuard(options);
                    }
                    else
                    {
                        app.UseDecompressionGuard();
                    }

                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapPost("/echo", async context =>
                        {
                            using var reader = new StreamReader(context.Request.Body);
                            var text = await reader.ReadToEndAsync();
                            await context.Response.WriteAsync(text);
                        });
                        endpoints.MapPost("/check-headers", async context =>
                        {
                            var hasEncoding = context.Request.Headers.ContainsKey("Content-Encoding");
                            var hasLength = context.Request.Headers.ContainsKey("Content-Length");
                            await context.Response.WriteAsync(hasEncoding || hasLength ? "headers-present" : "headers-removed");
                        });
                        endpoints.MapPost("/body-identity", async context =>
                        {
                            var same = ReferenceEquals(context.Items["original-body"], context.Request.Body);
                            await context.Response.WriteAsync(same ? "same-stream" : "different-stream");
                        });
                    });
                });
            });
        var host = builder.Start();
        return host.GetTestServer();
    }

    private static async Task<(JsonElement Problem, string Body)> ReadProblemDetails(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        string body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        return (document.RootElement.Clone(), body);
    }

    private static byte[] Compress(string encoding, string text) => Compress(encoding, Encoding.UTF8.GetBytes(text));

    private static byte[] Compress(string encoding, byte[] data)
    {
        using var output = new MemoryStream();
        using (Stream compressor = encoding switch
        {
            "gzip" => new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "br" => new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "deflate" => new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "zstd" => CreateZstdCompressor(output),
            _ => throw new ArgumentException($"Unsupported encoding: {encoding}", nameof(encoding)),
        })
        {
            compressor.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }

    private static Stream CreateZstdCompressor(Stream output)
    {
        var type = Type.GetType("System.IO.Compression.ZstandardStream, System.IO.Compression", throwOnError: false);
        if (type == null)
        {
            throw new NotSupportedException("Zstd not available");
        }

        var ctor = type.GetConstructor(new[] { typeof(Stream), typeof(CompressionLevel) });
        if (ctor == null)
        {
            throw new NotSupportedException();
        }

        return (Stream)ctor.Invoke(new object[] { output, CompressionLevel.Optimal });
    }
}
