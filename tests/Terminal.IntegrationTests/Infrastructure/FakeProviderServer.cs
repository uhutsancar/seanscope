using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Terminal.IntegrationTests.Infrastructure;

public sealed record RecordedRequest(string Host, string Path, string Query, IReadOnlyDictionary<string, string> Headers);

/// <summary>
/// Stands in for apinoktam and Alpaca on loopback, over TLS, so the worker's real transport runs unchanged
/// (no redirects, timeouts, body limit, WebSocket upgrade): the provider clients' SocketsHttpHandler is pointed at this
/// server with a ConnectCallback while every request still names the real host. Nothing leaves the machine.
/// </summary>
public sealed class FakeProviderServer : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly ConcurrentQueue<RecordedRequest> requests = new();

    private readonly string thumbprint;

    private FakeProviderServer(WebApplication app, string thumbprint)
    {
        this.app = app;
        this.thumbprint = thumbprint;
    }

    public int Port { get; private set; }

    /// <summary>Answers GET /v1/bist; the default serves the recorded sample.</summary>
    public Func<HttpContext, Task> Apinoktam { get; set; } = context => ServeFixtureAsync(context, "apinoktam-bist.json");

    /// <summary>Answers GET /v2/stocks/bars.</summary>
    public Func<HttpContext, Task> AlpacaBars { get; set; } = context => context.Response.WriteAsync("""{"bars":{},"next_page_token":null}""");

    /// <summary>Runs one accepted stream connection; the default refuses the upgrade.</summary>
    public Func<WebSocket, CancellationToken, Task>? Stream { get; set; }

    public IReadOnlyList<RecordedRequest> Requests => [.. requests];

    /// <summary>REST requests only: the WebSocket handshake is not an HTTP budget request.</summary>
    public int RestRequests(string? pathPrefix = null) =>
        requests.Count(r => r.Path != "/v2/iex" && (pathPrefix is null || r.Path.StartsWith(pathPrefix, StringComparison.Ordinal)));

    public static async Task<FakeProviderServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var certificate = CreateCertificate();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        var app = builder.Build();
        var server = new FakeProviderServer(app, certificate.GetCertHashString());
        app.UseWebSockets();
        app.Run(server.HandleAsync);
        await app.StartAsync();
        server.Port = new Uri(app.Urls.First()).Port;
        return server;
    }

    /// <summary>Points a provider transport at this server; only this server's own certificate is accepted.</summary>
    public void Attach(SocketsHttpHandler handler)
    {
        handler.ConnectCallback = async (_, cancellationToken) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            await socket.ConnectAsync(IPAddress.Loopback, Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == thumbprint;
    }

    public void Reset() => requests.Clear();

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }

    public static async Task ServeFixtureAsync(HttpContext context, string name)
    {
        context.Response.ContentType = "application/json";
        await context.Response.SendFileAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", name));
    }

    private async Task HandleAsync(HttpContext context)
    {
        requests.Enqueue(new RecordedRequest(
            context.Request.Host.Host,
            context.Request.Path.Value ?? "",
            context.Request.QueryString.Value ?? "",
            context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase)));
        switch (context.Request.Path.Value)
        {
            case "/v1/bist":
                await Apinoktam(context);
                break;
            case "/v2/stocks/bars":
                await AlpacaBars(context);
                break;
            case "/v2/iex" when context.WebSockets.IsWebSocketRequest && Stream is { } stream:
                using (var socket = await context.WebSockets.AcceptWebSocketAsync())
                {
                    await stream(socket, context.RequestAborted);
                }

                break;
            default:
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                break;
        }
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=fake-provider", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddDays(1));
        // Exported and reloaded so the private key is usable by SChannel on Windows.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
