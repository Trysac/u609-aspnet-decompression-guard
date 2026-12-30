using Microsoft.AspNetCore.Builder;

namespace Trysac.AspnetDecompressionGuard;

/// <summary>Extension methods for adding decompression guard middleware.</summary>
public static class DecompressionGuardApplicationBuilderExtensions
{
    /// <summary>Adds decompression guard middleware with default options.</summary>
    /// <param name="app">The application builder.</param>
    /// <returns>The application builder.</returns>
    public static IApplicationBuilder UseDecompressionGuard(this IApplicationBuilder app)
    {
        return app.UseMiddleware<DecompressionGuardMiddleware>(new DecompressionGuardOptions());
    }

    /// <summary>Adds decompression guard middleware with specified options.</summary>
    /// <param name="app">The application builder.</param>
    /// <param name="options">The options.</param>
    /// <returns>The application builder.</returns>
    public static IApplicationBuilder UseDecompressionGuard(this IApplicationBuilder app, DecompressionGuardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return app.UseMiddleware<DecompressionGuardMiddleware>(options);
    }
}
