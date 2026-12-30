namespace Trysac.AspnetDecompressionGuard;

/// <summary>A read-only stream that decompresses the underlying compressed stream while enforcing decompression limits.</summary>
public sealed class GuardedStream : Stream
{
    private const int MaxReadSize = 81_920;

    private readonly Stream _inner;
    private readonly CountingStream _compressedCounter;
    private readonly DecompressionGuardOptions _options;
    private long _decompressedBytes;

    internal GuardedStream(Stream inner, CountingStream compressedCounter, DecompressionGuardOptions options)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _compressedCounter = compressedCounter ?? throw new ArgumentNullException(nameof(compressedCounter));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <inheritdoc/>
    public override bool CanRead => _inner.CanRead;

    /// <inheritdoc/>
    public override bool CanSeek => false;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <inheritdoc/>
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc/>
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <inheritdoc/>
    public override void Flush() => _inner.Flush();

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <inheritdoc/>
    public override int Read(Span<byte> buffer)
    {
        CheckLimits();
        int read;
        try
        {
            read = _inner.Read(buffer[..AllowedLength(buffer.Length)]);
        }
        catch (Exception ex) when (IsCorruptBody(ex))
        {
            throw new CorruptBodyException(ex);
        }

        _decompressedBytes += read;
        CheckLimits();
        return read;
    }

    /// <inheritdoc/>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        CheckLimits();
        int read;
        try
        {
            read = await _inner.ReadAsync(buffer[..AllowedLength(buffer.Length)], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsCorruptBody(ex))
        {
            throw new CorruptBodyException(ex);
        }

        _decompressedBytes += read;
        CheckLimits();
        return read;
    }

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    // Reads at most one byte past the size limit, whatever the size of the caller's buffer.
    private int AllowedLength(int requested)
    {
        int allowed = Math.Min(requested, MaxReadSize);
        long remaining = _options.MaxDecompressedBytes - _decompressedBytes;
        return remaining < allowed ? (int)remaining + 1 : allowed;
    }

    // BrotliStream reports invalid data as InvalidOperationException. A failure of the request body itself is not corruption.
    private bool IsCorruptBody(Exception ex) =>
        !_compressedCounter.Faulted && (ex is InvalidDataException or (InvalidOperationException and not ObjectDisposedException));

    private void CheckLimits()
    {
        if (_decompressedBytes > _options.MaxDecompressedBytes)
        {
            throw new DecompressionLimitExceededException("size", _options.MaxDecompressedBytes);
        }
        if (_decompressedBytes >= _options.RatioThresholdBytes)
        {
            long compressed = _compressedCounter.BytesRead;
            if (compressed > 0 && (double)_decompressedBytes / compressed > _options.MaxRatio)
            {
                throw new DecompressionLimitExceededException("ratio", _options.MaxRatio);
            }
        }
    }
}
