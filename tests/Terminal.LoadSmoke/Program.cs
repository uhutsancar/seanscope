using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Terminal.LoadSmoke;

// plan-03 acceptance 7: N SignalR connections, each on M quote subscriptions, for a fixed time. Prints event age
// (receive time minus the quote's asOf) percentiles and the API process's memory over the run. A measurement only.
var options = SmokeOptions.Parse(args);
using var handler = new HttpClientHandler
{
    CookieContainer = new CookieContainer(),
    // The local API serves the ASP.NET Core development certificate.
    ServerCertificateCustomValidationCallback = (_, _, _, _) => options.ApiUrl.IsLoopback,
};
using var http = new HttpClient(handler) { BaseAddress = options.ApiUrl };
await SignInAsync(http);
var instruments = await FindInstrumentsAsync(http, options.Symbols);
Console.WriteLine($"{options.Connections} connections x {instruments.Count} symbols for {options.Duration}");

var ages = new AgeHistogram();
var connections = new List<HubConnection>(options.Connections);
var cookie = handler.CookieContainer.GetCookieHeader(options.ApiUrl);
for (var i = 0; i < options.Connections; i++)
{
    connections.Add(await ConnectAsync(options.ApiUrl, cookie, instruments, ages));
}

var memory = new MemorySampler(options.ApiPid);
memory.Sample();
var clock = Stopwatch.StartNew();
while (clock.Elapsed < options.Duration)
{
    await Task.Delay(options.SampleEvery);
    memory.Sample();
    Console.WriteLine(string.Create(
        CultureInfo.InvariantCulture,
        $"{clock.Elapsed:mm\\:ss} msgs={ages.Count} p50={ages.Percentile(0.50)}ms p95={ages.Percentile(0.95)}ms api_ws={memory.LastMegabytes:F0}MB"));
}

Console.WriteLine(string.Create(
    CultureInfo.InvariantCulture,
    $"RESULT msgs={ages.Count} resyncs={ages.Resyncs} p50={ages.Percentile(0.50)}ms p95={ages.Percentile(0.95)}ms p99={ages.Percentile(0.99)}ms max={ages.Max}ms"));
Console.WriteLine(memory.Summary());
await Task.WhenAll(connections.Select(c => c.DisposeAsync().AsTask()));

static async Task<HubConnection> ConnectAsync(Uri api, string cookie, List<Guid> instruments, AgeHistogram ages)
{
    var connection = new HubConnectionBuilder()
        .WithUrl(new Uri(api, "/hubs/market"), HttpTransportType.WebSockets, o =>
        {
            o.SkipNegotiation = true;
            o.Headers["Cookie"] = cookie;
            o.WebSocketConfiguration = socket => socket.RemoteCertificateValidationCallback = (_, _, _, _) => api.IsLoopback;
        })
        .AddMessagePackProtocol()
        .Build();
    connection.On<QuoteFrame>("quote", quote => ages.Record(quote.AsOf));
    connection.On<ResyncFrame>("resync", _ => ages.RecordResync());
    await connection.StartAsync();
    foreach (var id in instruments)
    {
        await connection.InvokeAsync<SubscribeFrame>("Subscribe", id, SmokeOptions.QuoteChannel, null);
    }

    return connection;
}

static async Task SignInAsync(HttpClient http)
{
    var csrf = await http.GetFromJsonAsync<CsrfToken>("/api/auth/csrf") ?? throw new InvalidOperationException("no CSRF token");
    using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/register")
    {
        Content = JsonContent.Create(new { email = $"load-{Guid.NewGuid():N}@example.test", password = $"Pw-{Guid.NewGuid():N}" }),
    };
    request.Headers.Add("X-CSRF-TOKEN", csrf.Token);
    using var response = await http.SendAsync(request);
    response.EnsureSuccessStatusCode();
}

static async Task<List<Guid>> FindInstrumentsAsync(HttpClient http, IReadOnlyList<string> symbols)
{
    var ids = new List<Guid>();
    foreach (var symbol in symbols)
    {
        var found = await http.GetFromJsonAsync<List<InstrumentRow>>($"/api/instruments?q={Uri.EscapeDataString(symbol)}&limit=1");
        ids.Add(found?.FirstOrDefault()?.Id ?? throw new InvalidOperationException($"{symbol} is not in the catalogue"));
    }

    return ids;
}
