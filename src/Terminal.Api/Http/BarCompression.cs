using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace Terminal.Api.Http;

/// <summary>
/// A bar page is large JSON (300 candles are tens of kilobytes), and when many charts open at once most of the time
/// goes into sending it. Only /api/bars is compressed: its body carries no secret, so compressing it over HTTPS gives
/// a BREACH-style attack nothing to recover.
/// </summary>
internal static class BarCompression
{
    private const string BarsPath = "/api/bars";

    public static IServiceCollection AddBarCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });
        services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        return services;
    }

    public static IApplicationBuilder UseBarCompression(this IApplicationBuilder app) =>
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments(BarsPath, StringComparison.OrdinalIgnoreCase),
            branch => branch.UseResponseCompression());
}
