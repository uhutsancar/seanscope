using Terminal.Hosting;
using Terminal.Hosting.Health;
using Terminal.Hosting.Telemetry;
using Terminal.MarketWorker;

var builder = WebApplication.CreateSlimBuilder(args);

// The worker is the only process that may read provider keys from the shared .env (plan-00 §12).
if (builder.Environment.IsDevelopment())
{
    builder.Configuration.AddDotEnvFile(builder.Environment.ContentRootPath, []);
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTerminalDatabase();
builder.Services.AddKafka();
builder.Services.AddRedis();
builder.Services.AddMarketWorker();
builder.Services.AddOutboundAllowlist();
builder.Services.AddTerminalTelemetry(builder.Configuration, "terminal-market-worker");

var app = builder.Build();
app.MapHealthEndpoints();
await app.RunAsync();
