using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>Where the test Kafka and Redis containers listen; nothing in the tests may reach the developer's own.</summary>
public sealed record MessagingEndpoints(string KafkaBootstrapServers, string RedisConfiguration);

// Extra settings, e.g. a live market mode with its own budget scope; a clock of its own, e.g. to let a session age.
public sealed class TerminalApiFactory(
    string connectionString,
    MessagingEndpoints messaging,
    IReadOnlyDictionary<string, string?>? settings = null,
    TimeProvider? time = null)
    : WebApplicationFactory<Program>
{
    public const string UnreachableDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=2";

    public static readonly Uri BaseAddress = new("https://localhost");

    public CapturedLogs Logs { get; } = new();

    public OutboundHttpRecorder OutboundHttp { get; } = new();

    public ApiSession CreateSession(string clientIp) =>
        new(CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = BaseAddress,
            AllowAutoRedirect = false,
        }), clientIp);

    /// <summary>A session whose cookies the test can read, e.g. to sign a SignalR connection in.</summary>
    public ApiSession CreateSession(string clientIp, CookieContainer cookies) =>
        new(CreateDefaultClient(BaseAddress, new CookieContainerHandler(cookies)), clientIp);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Database:ConnectionString", connectionString);
        builder.UseSetting("Kafka:BootstrapServers", messaging.KafkaBootstrapServers);
        builder.UseSetting("Redis:Configuration", messaging.RedisConfiguration);
        // Fills are driven by hand (FillProcessor) so quotes other tests put on Kafka never fill these orders.
        builder.UseSetting("Paper:FillEngine:Enabled", "false");
        // Tests write bars in long-past ranges; the daily 1m retention job is exercised directly instead.
        builder.UseSetting("Bars:MinuteRetentionDays", "0");
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter, ClientIpFromHeader>();
            services.AddSingleton<IStartupFilter, DropResponseOnHeader>();
            // Any HttpClient the app could create is routed to the recorder, so a test can prove nothing went out.
            services.AddHttpClient();
            services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => OutboundHttp.CreateHandler()));
        });
        if (time is not null)
        {
            builder.ConfigureTestServices(services => services.AddSingleton(time));
        }
    }

    private sealed class ClientIpFromHeader : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(ApiSession.ClientIpHeader, out var ip))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

/// <summary>
/// Simulates a response lost on the way back: the request runs to completion (its transaction commits), then the
/// connection is aborted before a byte of the response reaches the client.
/// </summary>
internal sealed class DropResponseOnHeader : IStartupFilter
{
    public const string Header = "X-Test-Drop-Response";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            if (!context.Request.Headers.ContainsKey(Header))
            {
                await nextMiddleware(context);
                return;
            }

            var original = context.Response.Body;
            await using var buffer = new MemoryStream();
            context.Response.Body = buffer;
            await nextMiddleware(context);
            context.Response.Body = original;
            context.Abort();
        });
        next(app);
    };
}
