# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed

- `deflate` bodies are decoded as zlib, the format HTTP defines, instead of raw deflate.
- Corrupt Brotli bodies return `400`, and an `InvalidDataException` thrown by the endpoint is no longer reported as a corrupt body.
- The original request body is restored and the decoders are disposed after each request.
- `ReadAsync` with an array no longer falls back to a synchronous read.
- The limits apply to every layer of a nested encoding, and reads stop one byte past the size limit.
- Rejections after the response started are counted, and headers of the abandoned response are removed.
- `zstd` uses the type name shipped in .NET 11.

### Changed

- Invalid option values throw `ArgumentOutOfRangeException`.

### Added

- Added `UseDecompressionGuard` middleware with limits on decompressed size, ratio, and encodings, returning problem+json errors and metrics.
- Initial project structure from the factory utility template.
