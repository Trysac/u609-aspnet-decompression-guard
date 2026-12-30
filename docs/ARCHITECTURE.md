# Architecture

## Request flow

1. `UseDecompressionGuard` adds `DecompressionGuardMiddleware`, which validates its options once.
2. A request without `Content-Encoding` goes to the next middleware unchanged.
3. More values than `MaxEncodings`, or an unknown value, is rejected with `415` before anything is decoded.
4. The middleware wraps the request body and puts the result in `Request.Body`:

   ```text
   request body -> CountingStream -> decoder -> GuardedStream -> endpoint
   ```

   With several encodings, `decoder -> GuardedStream` repeats once per encoding, last encoding first.
5. The endpoint reads the body. Decoding is lazy: nothing is decompressed until it reads.
6. Failures raised by a read return to the middleware, which writes the problem document.
7. The original body is restored and the decoders are disposed, also after a failure.

## Components

| File                              | Responsibility                                                                  |
| --------------------------------- | ------------------------------------------------------------------------------- |
| `DecompressionGuardMiddleware.cs` | Parses the header, builds the stream chain, maps failures to responses, metric. |
| `GuardedStream.cs`                | Counts decoded bytes, applies the limits, marks decoder failures as corruption. |
| `CountingStream.cs`               | Counts compressed bytes and records whether the request body itself failed.     |
| `DecompressionGuardOptions.cs`    | Limits and their validation.                                                    |
| `Exceptions.cs`                   | Internal exceptions, one per kind of rejection.                                 |

## Decisions

- Limits are checked before and after each read. A read asks for at most one byte more than the size limit allows, so a large caller buffer cannot pass it.
- Only decoder failures become `400`. An `InvalidDataException` thrown by the endpoint, and an error of the request body itself, propagate unchanged.
- `deflate` uses `ZLibStream`, because HTTP defines that coding as the zlib format.
- `ZstandardStream` is found by reflection: the library targets .NET 10, where the type does not exist.
