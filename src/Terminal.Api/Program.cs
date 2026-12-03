using Terminal.Api;
using Terminal.Api.Database;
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

var roles = builder.Services.AddApiRoles(builder.Configuration);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTerminalDatabase();
builder.Services.AddKafka();
builder.Services.AddRedis();
builder.Services.AddApiProblemDetails();
builder.Services.AddExceptionHandler<DependencyUnavailableHandler>();
builder.Services.AddExceptionHandler<DatabaseConflictHandler>();
builder.Services.AddRequestLogging();
builder.Services.AddApiRateLimiting();
builder.Services.AddCsrfProtection();
builder.Services.AddBarCompression();
builder.Services.AddIdentityModule();
if (roles.HasFlag(ApiRoles.Live))
{
    builder.Services.AddHubSessionChecks();
}

builder.Services.AddMarketReadModule(roles);
builder.Services.AddWorkspaceModule();
builder.Services.AddPaperTradingModule(roles);
builder.Services.AddAlertsModule(roles);
builder.Services.LogDatabaseFailuresOnce();
builder.Services.AddOutboundAllowlist();
builder.Services.AddSingleton<ClientTelemetry>();
builder.Services.AddTerminalTelemetry(builder.Configuration, "terminal-api");
if (roles.HasFlag(ApiRoles.Background))
{
    builder.Services.AddPostgresStats(builder.Configuration);
    builder.Services.AddRedisStats(builder.Configuration);
}

var app = builder.Build();

if (AdminCommands.Parse(args) is { } command)
{
    return await AdminCommands.RunAsync(command, app.Services, app.Lifetime.ApplicationStopping);
}

if (app.Environment.IsDevelopment())
{
    await ModuleMigrator.MigrateOnStartAsync(app.Services, app.Logger, app.Lifetime.ApplicationStopping);
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseBarCompression();
app.UseHttpLogging();
app.UseAuthentication();
app.UseRateLimiter();
app.UseCsrfValidation();
app.UseAuthorization();

app.MapHealthEndpoints();
if (roles.HasFlag(ApiRoles.Http))
{
    app.MapCsrfEndpoint();
    app.MapIdentityEndpoints();
    app.MapMarketReadEndpoints();
    app.MapWorkspaceEndpoints();
    app.MapPaperTradingEndpoints();
    app.MapAlertsEndpoints();
    ClientTelemetry.MapClientTelemetry(app);
}

if (roles.HasFlag(ApiRoles.Live))
{
    app.MapMarketReadHubs();
    app.MapPaperTradingHubs();
    app.MapAlertsHubs();
}

await app.RunAsync();
return 0;
