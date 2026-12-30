# Trysac.AspnetDecompressionGuard

Request decompression for ASP.NET Core with limits on size, ratio and nested encodings that stop decompression bombs early. A few kilobytes of gzip can expand to gigabytes and exhaust the server; the middleware decompresses the body as a stream and stops as soon as a size or ratio limit is passed. It decodes `gzip`, `br`, `deflate` and, when the platform provides `System.IO.Compression.ZstandardStream` (.NET 11), `zstd`. The `zstd` path has not been run in the tests on .NET 10, which has no such type; there, `zstd` is an unknown encoding and gets `415`.

## Installation

The package is not published to NuGet. Clone the repository and reference the project:

```bash
git clone https://github.com/Trysac/u609-aspnet-decompression-guard.git
dotnet add <your project> reference u609-aspnet-decompression-guard/src/Library.csproj
```

## Usage

```csharp
using Trysac.AspnetDecompressionGuard;
var app = WebApplication.CreateBuilder(args).Build();
app.UseDecompressionGuard();
app.MapPost("/echo", async context =>
{
    using var reader = new StreamReader(context.Request.Body);
    await context.Response.WriteAsync(await reader.ReadToEndAsync());
});
app.Run();
```

The middleware decodes the request body and replaces `HttpContext.Request.Body` with a `GuardedStream` that enforces the limits. Requests without `Content-Encoding` pass unchanged with the same body stream instance. `Content-Encoding` and `Content-Length` are removed from the request after decoding. The original body stream is restored, and the decoders are disposed, when the rest of the pipeline returns.

`deflate` means the zlib format, as RFC 9110 defines it; raw deflate data without the zlib header is rejected as corrupt.

Public API:

- `UseDecompressionGuard()` adds `DecompressionGuardMiddleware` with default options; `UseDecompressionGuard(DecompressionGuardOptions)` uses the supplied options.
- `DecompressionGuardOptions`: `MaxDecompressedBytes` (default 1 GiB), `MaxRatio` (default 100), `RatioThresholdBytes` (default 65,536), `MaxEncodings` (default 1). Invalid values throw `ArgumentOutOfRangeException` when the pipeline is built.
- `GuardedStream`: read-only `Stream` exposed as `Request.Body`; limits are checked on each `Read`/`ReadAsync`.
- Errors: `413 Payload Too Large` for size or ratio; `415 Unsupported Media Type` for more than `MaxEncodings` values or an unknown encoding (with an `Accept-Encoding` header listing supported values); `400 Bad Request` for corrupt compressed data. A truncated body is not reported: the .NET decoders end the stream without an error, so the endpoint reads the part that arrived. Responses are `application/problem+json` with `type`, `title`, `status` and extension `limit`; they never contain body bytes. If the endpoint already started its response, the status cannot change: the read fails, the response keeps its status, and the rejection is logged and counted.
- Metric: each rejection increments the `decompression_guard.rejected` counter with tag `reason` (`size`, `ratio`, `too_many_encodings`, `unsupported_encoding`, `corrupt_body`).

## Why does the project reference `Microsoft.AspNetCore.OpenApi`?

The project file has no `FrameworkReference`; the ASP.NET Core shared framework arrives transitively through the package `Microsoft.AspNetCore.OpenApi`. This keeps the project self-contained and compatible with .NET 10's minimal hosting model.

## How to verify

```bash
dotnet restore Library.sln --locked-mode
dotnet test Library.sln
dotnet run --project scripts/Check --
```

The middleware tests run a real ASP.NET Core pipeline with `Microsoft.AspNetCore.TestHost` and use no network.

## Conformance suite

A conformance suite was not run: no external conformance tool is used for this project. `ci/conformance-setup.sh` installs nothing and exits 0; there is no downloaded artefact whose SHA-256 checksum could be pinned.

## Threat model

See [docs/SECURITY.md](docs/SECURITY.md) for the defended and not-defended cases and the real limits.

## License

MIT
