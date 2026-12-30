# Project record

## Objective

Request decompression for ASP.NET Core with limits on size, ratio and nested encodings that stop decompression bombs early.

## Scope

- In scope: `UseDecompressionGuard` middleware, `DecompressionGuardOptions`, `GuardedStream`, request decoding for `gzip`, `br`, `deflate` and platform-provided `zstd`, size/ratio/encoding limits, RFC 7807 `application/problem+json` errors, and the `decompression_guard.rejected` metric.
- Out of scope: response compression, archive formats such as ZIP, and rate limiting.
- The public API is documented in [README.md](../README.md) and exercised by the tests in `tests/`.

## Timeline

| Date | Event                                                 |
| ---- | ----------------------------------------------------- |
| 2026 | Repository created from the factory utility template. |

## Effort metrics

Effort figures are recorded by the factory; unmeasured entries are shown as `pending measurement`.

| Metric                  | Value               |
| ----------------------- | ------------------- |
| Tokens (input / output) | 4076633 / 144901    |
| Hours (human)           | pending measurement |
| Cost (USD)              | 0.2560              |
