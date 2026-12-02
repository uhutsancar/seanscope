using System.Collections.Frozen;
using Microsoft.Extensions.DependencyInjection;

namespace Terminal.Hosting;

/// <summary>
/// Outgoing HTTP may only reach the market-data hosts. Brokerage order and account hosts are refused
/// before any byte leaves the process, whatever code builds the request.
/// </summary>
public static class OutboundAllowlist
{
    public static readonly FrozenSet<string> AllowedHosts = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "data.alpaca.markets",
        "stream.data.alpaca.markets",
        "api.apinoktam.erenozdemir.com.tr");

    /// <summary>Only TLS: https, and wss for the stream handshake (SocketsHttpHandler sends it with the wss scheme).</summary>
    public static bool IsAllowed(Uri? uri) =>
        uri is { IsAbsoluteUri: true }
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeWss)
        && AllowedHosts.Contains(uri.IdnHost);

    /// <summary>Puts the allowlist in front of every HttpClient the container builds.</summary>
    public static IServiceCollection AddOutboundAllowlist(this IServiceCollection services)
    {
        services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler(() => new AllowlistHandler()));
        return services;
    }
}

public sealed class OutboundHostRefusedException(Uri? uri)
    : InvalidOperationException($"Outgoing request to '{uri?.IdnHost}' refused: the host is not on the allowlist.");

public sealed class AllowlistHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        OutboundAllowlist.IsAllowed(request.RequestUri)
            ? base.SendAsync(request, cancellationToken)
            : throw new OutboundHostRefusedException(request.RequestUri);
}
