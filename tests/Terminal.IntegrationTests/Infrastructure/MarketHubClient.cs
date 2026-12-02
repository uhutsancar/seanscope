using System.Net;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>
/// A SignalR client for a hub (default /hubs/market) inside the test server. The test server has no WebSocket listener, so the
/// client long-polls through its in-memory handler, with the MessagePack protocol the web app uses.
/// </summary>
internal static class MarketHubClient
{
    public static HubConnection Create(TerminalApiFactory factory, CookieContainer? cookies, string path = "/hubs/market") =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(TerminalApiFactory.BaseAddress, path), HttpTransportType.LongPolling, options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                if (cookies is not null)
                {
                    options.Headers["Cookie"] = cookies.GetCookieHeader(TerminalApiFactory.BaseAddress);
                }
            })
            .AddMessagePackProtocol()
            .Build();
}
