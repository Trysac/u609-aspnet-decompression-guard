namespace Trysac.AspnetDecompressionGuard;

internal class DecompressionException : Exception
{
    public DecompressionException(string message, Exception? innerException = null) : base(message, innerException) { }
}

internal sealed class DecompressionLimitExceededException : DecompressionException
{
    public DecompressionLimitExceededException(string reason, object limit)
        : base($"Decompression limit exceeded: {reason}")
    {
        Reason = reason;
        Limit = limit;
    }

    public string Reason { get; }
    public object Limit { get; }
}

internal sealed class UnsupportedEncodingException : DecompressionException
{
    public UnsupportedEncodingException(string encoding) : base($"Unsupported Content-Encoding: {encoding}") { }
}

internal sealed class CorruptBodyException : DecompressionException
{
    public CorruptBodyException(Exception innerException) : base("The compressed request body is corrupt.", innerException) { }
}
