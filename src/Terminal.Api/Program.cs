using Terminal.Api;
using Terminal.Api.Http;
using Terminal.Hosting;
using Terminal.Hosting.Health;
using Terminal.Hosting.Telemetry;
using Terminal.Modules.Alerts;
using Terminal.Modules.Identity;
using Terminal.Modules.MarketRead;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.Workspace;

var builder = WebApplication.CreateBuilder(args);

if (builder.Environment.IsDevelopment())
{
    builder.Configuration.AddDotEnvFile(builder.Environment.ContentRootPath, DotEnvFile.WorkerOnlyKeyPrefixes);
}

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTerminalDatabase();
builder.Services.AddKafka();
builder.Services.AddRedis();
builder.Services.AddApiProblemDetails();
builder.Services.AddExceptionHandler<DependencyUnavailableHandler>();
builder.Services.AddRequestLogging();
builder.Services.AddApiRateLimiting();
builder.Services.AddCsrfProtection();
builder.Services.AddIdentityModule();
builder.Services.AddMarketReadModule();
builder.Services.AddWorkspaceModule();
builder.Services.AddPaperTradingModule();
builder.Services.AddAlertsModule();
builder.Services.AddOutboundAllowlist();
builder.Services.AddSingleton<ClientTelemetry>();
builder.Services.AddTerminalTelemetry(builder.Configuration, "terminal-api");
builder.Services.AddPostgresStats(builder.Configuration);

var app = builder.Build();

if (AdminCommands.Parse(args) is { } command)
{
    return await AdminCommands.RunAsync(command, app.Services, app.Lifetime.ApplicationStopping);
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseHttpLogging();
app.UseAuthentication();
app.UseRateLimiter();
app.UseCsrfValidation();
app.UseAuthorization();

app.MapHealthEndpoints();
app.MapCsrfEndpoint();
app.MapIdentityEndpoints();
app.MapMarketReadEndpoints();
app.MapWorkspaceEndpoints();
app.MapPaperTradingEndpoints();
app.MapAlertsEndpoints();
ClientTelemetry.MapClientTelemetry(app);

await app.RunAsync();
return 0;
