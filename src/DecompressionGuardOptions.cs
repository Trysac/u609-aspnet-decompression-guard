namespace Trysac.AspnetDecompressionGuard;

/// <summary>Options for the decompression guard middleware.</summary>
public sealed class DecompressionGuardOptions
{
    /// <summary>Gets or sets the maximum number of decompressed bytes allowed. Defaults to 1 GiB.</summary>
    public long MaxDecompressedBytes { get; set; } = 1_073_741_824;

    /// <summary>Gets or sets the maximum decompression ratio (decompressed / compressed). Defaults to 100.</summary>
    public double MaxRatio { get; set; } = 100;

    /// <summary>Gets or sets the number of decompressed bytes that must be produced before the ratio check is applied. Defaults to 65,536 bytes.</summary>
    public long RatioThresholdBytes { get; set; } = 65_536;

    /// <summary>Gets or sets the maximum number of Content-Encoding values allowed. Defaults to 1.</summary>
    public int MaxEncodings { get; set; } = 1;

    /// <summary>Throws when a value would disable a limit or reject every request.</summary>
    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxDecompressedBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(RatioThresholdBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxEncodings);
        if (double.IsNaN(MaxRatio))
        {
            throw new ArgumentOutOfRangeException(nameof(MaxRatio), MaxRatio, "The ratio must be a number.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxRatio);
    }
}
