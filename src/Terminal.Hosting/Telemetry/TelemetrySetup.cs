using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Terminal.Hosting.Telemetry;

public static class TelemetrySetup
{
    public const string EndpointKey = "Telemetry:OtlpEndpoint";
    private static readonly TimeSpan ExportTimeout = TimeSpan.FromSeconds(10);
    private static readonly string[] Meters = ["Terminal.*", "Npgsql", "Microsoft.AspNetCore.Http.Connections", "Microsoft.AspNetCore.Server.Kestrel"];
    private static readonly string[] Sources = [MessagingTrace.SourceName, "Npgsql", "Microsoft.AspNetCore.SignalR.Server"];

    /// <summary>
    /// Latency buckets in seconds for the plan-07 histograms: fine enough below one second for p50/p95/p99.
    /// </summary>
    public static readonly IReadOnlyList<double> LatencyBuckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.15, 0.2, 0.25, 0.3, 0.4, 0.5, 0.75, 1, 1.5, 2.5, 5, 10];

    /// <summary>Off unless an OTLP endpoint is configured, so tests and plain dev runs export nothing.</summary>
    public static IServiceCollection AddTerminalTelemetry(this IServiceCollection services, IConfiguration configuration, string serviceName)
    {
        if (!Uri.TryCreate(configuration[EndpointKey], UriKind.Absolute, out var endpoint))
        {
            return services;
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation(options => options.Filter = context => !context.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation()
                .AddSource(Sources)
                .AddOtlpExporter(options => Configure(options, endpoint)))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(Meters)
                .AddOtlpExporter(options => Configure(options, endpoint)));
        return services;
    }

    // The collector is local infrastructure, not a market-data host. Its client is built here because the outbound
    // allowlist wraps every factory-made HttpClient and would refuse the export.
    private static void Configure(OtlpExporterOptions options, Uri endpoint)
    {
        options.Endpoint = endpoint;
        options.Protocol = OtlpExportProtocol.Grpc;
        options.HttpClientFactory = () => new HttpClient { Timeout = ExportTimeout };
    }
}
