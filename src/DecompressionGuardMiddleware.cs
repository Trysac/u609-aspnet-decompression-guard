using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Trysac.AspnetDecompressionGuard;

/// <summary>ASP.NET Core middleware that applies decompression limits to request bodies.</summary>
public sealed class DecompressionGuardMiddleware
{
    private static readonly Meter Meter = new("decompression_guard");
    private static readonly Counter<long> RejectedCounter = Meter.CreateCounter<long>(
        "decompression_guard.rejected", "requests", "Number of requests rejected due to decompression limits");

    private static readonly Action<ILogger, int, Exception?> LogResponseStarted = LoggerMessage.Define<int>(
        LogLevel.Warning,
        new EventId(1, "ResponseAlreadyStarted"),
        "Cannot reject request with status {StatusCode} because response has already started.");

    // ZstandardStream is part of .NET 11; on .NET 10 the type is missing and zstd is reported as unsupported.
    private static readonly Type? ZstdType =
        Type.GetType("System.IO.Compression.ZstandardStream, System.IO.Compression", throwOnError: false);

    // Headers that describe the abandoned response and would be wrong for the problem document.
    private static readonly string[] EntityHeaders =
        ["Content-Length", "Content-Encoding", "Content-Language", "Content-Range", "Content-Disposition", "ETag", "Last-Modified"];

    private readonly RequestDelegate _next;
    private readonly DecompressionGuardOptions _options;
    private readonly ILogger<DecompressionGuardMiddleware> _logger;

    /// <summary>Initializes a new instance of the <see cref="DecompressionGuardMiddleware"/> class.</summary>
    /// <param name="next">The next middleware in the pipeline.</param>
    /// <param name="options">The decompression guard options.</param>
    /// <param name="logger">The logger.</param>
    public DecompressionGuardMiddleware(RequestDelegate next, DecompressionGuardOptions options, ILogger<DecompressionGuardMiddleware> logger)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options.Validate();
    }

    /// <summary>Invokes the middleware.</summary>
    /// <param name="context">The HTTP context.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("Content-Encoding", out var encodingValues))
        {
            await _next(context);
            return;
        }

        var encodings = ParseEncodings(encodingValues.ToString());
        if (encodings.Count == 0)
        {
            await _next(context);
            return;
        }

        if (encodings.Count > _options.MaxEncodings)
        {
            await RejectAsync(context, "too_many_encodings", 415, _options.MaxEncodings);
            return;
        }

        Stream originalBody = context.Request.Body;
        Stream? decoded = null;
        try
        {
            var compressed = new CountingStream(originalBody);
            for (int i = encodings.Count - 1; i >= 0; i--)
            {
                // Each layer has its own guard, so an intermediate layer cannot expand without limit either.
                decoded = new GuardedStream(CreateDecompressionStream(encodings[i], decoded ?? compressed), compressed, _options);
            }

            context.Request.Body = decoded!;
            context.Request.Headers.Remove("Content-Encoding");
            context.Request.Headers.Remove("Content-Length");

            await _next(context);
        }
        catch (DecompressionLimitExceededException ex)
        {
            await RejectAsync(context, ex.Reason, 413, ex.Limit);
        }
        catch (UnsupportedEncodingException)
        {
            await RejectAsync(context, "unsupported_encoding", 415, null);
        }
        catch (CorruptBodyException)
        {
            await RejectAsync(context, "corrupt_body", 400, null);
        }
        finally
        {
            context.Request.Body = originalBody;
            if (decoded != null)
            {
                await decoded.DisposeAsync();
            }
        }
    }

    private static List<string> ParseEncodings(string headerValue)
    {
        return headerValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                          .Select(e => e.ToLowerInvariant())
                          .ToList();
    }

    internal static Stream CreateDecompressionStream(string encoding, Stream input)
    {
        switch (encoding)
        {
            case "gzip":
                return new GZipStream(input, CompressionMode.Decompress);
            case "br":
                return new BrotliStream(input, CompressionMode.Decompress);
            case "deflate":
                // The HTTP "deflate" coding is the zlib format (RFC 9110, section 8.4.1.2), not raw deflate.
                return new ZLibStream(input, CompressionMode.Decompress);
            case "zstd":
                return CreateZstdStream(input);
            default:
                throw new UnsupportedEncodingException(encoding);
        }
    }

    private static Stream CreateZstdStream(Stream input)
    {
        var ctor = ZstdType?.GetConstructor(new[] { typeof(Stream), typeof(CompressionMode) });
        if (ctor == null)
        {
            throw new UnsupportedEncodingException("zstd");
        }
        return (Stream)ctor.Invoke(new object[] { input, CompressionMode.Decompress });
    }

    private async Task RejectAsync(HttpContext context, string reason, int statusCode, object? limit = null)
    {
        var tags = new TagList { { "reason", reason } };
        RejectedCounter.Add(1, tags);

        if (context.Response.HasStarted)
        {
            LogResponseStarted(_logger, statusCode, null);
            return;
        }

        var problem = new Dictionary<string, object?>
        {
            ["type"] = $"https://httpstatuses.com/{statusCode}",
            ["title"] = GetTitle(reason),
            ["status"] = statusCode,
            ["limit"] = limit,
        };

        foreach (string header in EntityHeaders)
        {
            context.Response.Headers.Remove(header);
        }

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/problem+json";
        if (reason == "unsupported_encoding")
        {
            context.Response.Headers["Accept-Encoding"] = GetSupportedEncodings();
        }
        var json = JsonSerializer.Serialize(problem);
        await context.Response.WriteAsync(json);
    }

    private static string GetTitle(string reason) => reason switch
    {
        "size" => "Decompressed body too large",
        "ratio" => "Decompression ratio too high",
        "too_many_encodings" => "Too many content encodings",
        "unsupported_encoding" => "Unsupported content encoding",
        "corrupt_body" => "Corrupt compressed body",
        _ => "Decompression limit exceeded",
    };

    private static string GetSupportedEncodings()
    {
        var encodings = new List<string> { "gzip", "br", "deflate" };
        if (ZstdType != null)
        {
            encodings.Add("zstd");
        }
        return string.Join(", ", encodings);
    }
}
