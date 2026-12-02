using System.Diagnostics.Metrics;
using Terminal.Contracts;

namespace Terminal.Api.Http;

/// <summary>Sampled click-to-paint times from the browser. Numbers only: no user, page or element is recorded.</summary>
public sealed record ClientTelemetryBatch(double[]? ClickToPaintMs);

internal sealed class ClientTelemetry
{
    public const string RateLimitPolicy = "client-telemetry";
    public const int MaxSamples = 50;
    public const double MaxMilliseconds = 10_000;
    private static readonly double[] Buckets = [8, 16, 33, 50, 75, 100, 150, 200, 300, 500, 1000, 2000];

    private readonly Histogram<double> clickToPaint;

    public ClientTelemetry(IMeterFactory meters)
    {
        var meter = meters.Create("Terminal.Api.Client");
        clickToPaint = meter.CreateHistogram(
            "ui_click_to_paint_ms",
            "ms",
            "Browser click to the next painted frame, sampled.",
            null,
            new InstrumentAdvice<double> { HistogramBucketBoundaries = Buckets });
    }

    public static IEndpointRouteBuilder MapClientTelemetry(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/telemetry", Record).RequireAuthorization().RequireRateLimiting(RateLimitPolicy);
        return endpoints;
    }

    private static IResult Record(ClientTelemetryBatch batch, ClientTelemetry telemetry)
    {
        var samples = batch.ClickToPaintMs ?? [];
        if (samples.Length > MaxSamples || samples.Any(value => !double.IsFinite(value) || value < 0 || value > MaxMilliseconds))
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]> { ["clickToPaintMs"] = [$"En fazla {MaxSamples} değer, her biri 0–{MaxMilliseconds} ms."] },
                extensions: new Dictionary<string, object?> { ["code"] = ErrorCodes.ValidationFailed });
        }

        foreach (var value in samples)
        {
            telemetry.clickToPaint.Record(value);
        }

        return Results.NoContent();
    }
}
