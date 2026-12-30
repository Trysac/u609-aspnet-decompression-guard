# Use streaming decompression with incremental limits

Status: accepted (generated, pending human review)

## Context

Decompression bombs can exhaust server resources if request bodies are decompressed without limits. A streaming middleware that enforces size and ratio limits during decompression is needed.

## Decision

Implement middleware that wraps the request body in a GuardedStream that decompresses on-the-fly and checks limits after each read. Size and ratio are enforced incrementally; the ratio check uses a counting stream to track compressed bytes. Errors are returned as RFC 7807 problem+json.

## Consequences

Resource usage is bounded and attacks are stopped early. The architecture requires careful handling of streams and exceptions; all decompression streams are stacked in reverse order of the Content-Encoding header. The middleware is transport-agnostic and works with any ASP.NET Core pipeline.
