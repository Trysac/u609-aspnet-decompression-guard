# Security Considerations

The decompression guard defends against decompression bombs and similar request-body amplification attacks.

## Defended

- Maximum decompressed size: `MaxDecompressedBytes` (default 1 GiB). Reads stop once the decompressed output would exceed the limit; the response is `413`.
- Compression ratio: `MaxRatio` (default 100) is checked after `RatioThresholdBytes` (default 65,536) decompressed bytes; a body over the ratio receives `413`.
- Nested encodings: `MaxEncodings` (default 1) rejects more than one `Content-Encoding` value with `415`. When more are allowed, the size and ratio limits apply to every layer.
- Unknown encodings: values other than `gzip`, `br`, `deflate` and platform-supported `zstd` are rejected with `415`; the response includes an `Accept-Encoding` header listing supported values.
- Corrupt compressed data: decoding failures produce `400`, not `500`.
- Early termination: limits are checked on each `Read`/`ReadAsync` through `GuardedStream`, so decoding stops as soon as a limit is exceeded.
- Error responses: `application/problem+json` with `type`, `title`, `status` and extension `limit`; body bytes are never included.
- Observation: each rejection increments the `decompression_guard.rejected` counter with a `reason` tag (`size`, `ratio`, `too_many_encodings`, `unsupported_encoding`, `corrupt_body`).

## Not defended

- Response compression or decompression.
- Archive formats such as ZIP; only `Content-Encoding` streams are handled.
- Rate limiting or request admission control.
- Content validation after decompression; decoded bytes are passed to the application unchanged.
- Bodies the endpoint never reads: decoding happens on read, so an unread corrupt or oversized body is not rejected.
- Rejection after the response started: the read fails, but the client keeps the status already sent.
- Truncated bodies: the .NET decoders end the stream without an error, so the endpoint reads partial data.
- Compressed request size; only decompressed output is measured.
- Platforms without `System.IO.Compression.ZstandardStream` (before .NET 11): `zstd` is treated as unsupported.
- Attacks that do not use `Content-Encoding`.

For production deployments, configure limits for the application and monitor the `decompression_guard.rejected` metric.
