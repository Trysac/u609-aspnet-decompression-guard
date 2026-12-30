# Testing

## Running

```sh
dotnet test Library.sln                # xUnit and FsCheck tests
dotnet run --project scripts/Check --  # every gate, as CI and the factory run it
```

## Policy

- Line coverage of the library, measured by coverlet, must stay at or above 80 %; the gate fails below it.
- Tests exercise the public API and assert observable effects: status codes, response bodies, headers, metric values and thrown exceptions.
- Tests are deterministic: no network, no wall clock and no dependence on test order.
- Each bug fix starts with a failing test that reproduces it.

## Tiers

- Local tier: all tests in `tests/` run with `dotnet test Library.sln`. The middleware tests use `Microsoft.AspNetCore.TestHost` to run a real ASP.NET Core pipeline.
- There is no CI-only conformance tier in this repository; no external conformance tool is used and no test requires a download.

## Layout

Tests live in `tests/` in the namespace `Trysac.AspnetDecompressionGuard.Tests`:

- `DecompressionGuardMiddlewareTests.cs`: middleware pipeline behavior for the acceptance scenarios: `gzip`, `br`, `deflate` and platform-supported `zstd`; `413` size and ratio limits; `415` for too many or unknown encodings; `400` for corrupt bodies; RFC 7807 `application/problem+json` responses; header removal; passthrough without `Content-Encoding`; and the `decompression_guard.rejected` metric read with `MeterListener`.
- `DecodingFailureTests.cs`: corrupt bodies, zlib `deflate`, failures that are not corruption, limits on nested layers, disposal, and option validation.
- `GuardedStreamTests.cs`: `GuardedStream` read behavior and early termination when the size or ratio limit is exceeded.
- `MiddlewareBranchTests.cs`: option and `Content-Encoding` parsing branches.
- `StreamBehaviorTests.cs`: `Stream` member behavior exposed by `GuardedStream`.
