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

public sealed class MiddlewareBranchTests
{
    [Fact]
    public async Task PassesThroughWhenContentEncodingHasNoEntries()
    {
        using var server = CreateServer(new DecompressionGuardOptions(), async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            await context.Response.WriteAsync(await reader.ReadToEndAsync());
        });
        var client = server.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/")
        {
            Content = new StringContent("plain body")
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", ",");

        var response = await client.SendAsync(request);

        response.EnsureSuccessStatusCode();
        Assert.Equal("plain body", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LimitExceededAfterResponseStartedKeepsStartedResponse()
    {
        var options = new DecompressionGuardOptions { MaxDecompressedBytes = 1024, MaxRatio = 1e9 };
        using var server = CreateServer(options, async context =>
        {
            await context.Response.WriteAsync("started");
            await context.Response.Body.FlushAsync();
            using var reader = new StreamReader(context.Request.Body);
            await reader.ReadToEndAsync();
        });
        var client = server.CreateClient();
        var compressed = Compress(new string('a', 64 * 1024));
        var request = new HttpRequestMessage(HttpMethod.Post, "/")
        {
            Content = new ByteArrayContent(compressed)
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Encoding", "gzip");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("started", await response.Content.ReadAsStringAsync());
    }

    private static TestServer CreateServer(DecompressionGuardOptions options, RequestDelegate handler)
    {
        var host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.Configure((IApplicationBuilder app) =>
                {
                    app.UseDecompressionGuard(options);
                    app.Run(handler);
                });
            })
            .Start();
        return host.GetTestServer();
    }

    private static byte[] Compress(string text)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            gzip.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }
}
