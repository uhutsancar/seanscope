using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Terminal.Contracts;
using Terminal.Contracts.Market;
using Terminal.Modules.MarketRead.MarketData;

namespace Terminal.Modules.MarketRead.Live;

/// <summary>
/// /hubs/market. Only signed-in users connect; errors carry the ErrorCodes code first. A user holds a bounded number
/// of connections per instance, and each connection's Subscribe/Unsubscribe calls are rate limited.
/// </summary>
[Authorize]
internal sealed class MarketHub(
    LiveSubscriptions subscriptions,
    InstrumentDirectory directory,
    FeedStatusMonitor feeds,
    MarketFeeds selection,
    HubConnectionCounter connections,
    IOptions<MarketHubOptions> options,
    TimeProvider time) : Hub
{
    private const string BudgetItem = "callBudget";
    private const string CountedItem = "counted";

    public async Task<SubscribeResult> Subscribe(Guid instrumentId, string[] channels, string? interval)
    {
        SpendCall();
        var (instrument, keys) = await ResolveAsync(instrumentId, channels, interval);
        if (!subscriptions.Add(Context.ConnectionId, instrumentId, keys))
        {
            throw new HubException($"{ErrorCodes.ValidationFailed}: Bir bağlantı en fazla {LiveSubscriptions.MaxPerConnection} abonelik tutabilir.");
        }

        return new SubscribeResult(selection.For(instrument.Market), feeds.StatusFor(instrument.Market, null, instrumentId));
    }

    public async Task Unsubscribe(Guid instrumentId, string[] channels, string? interval)
    {
        SpendCall();
        var (_, keys) = await ResolveAsync(instrumentId, channels, interval);
        subscriptions.Remove(Context.ConnectionId, instrumentId, keys);
    }

    /// <summary>Status is otherwise broadcast only on change, so a new connection is told the current one first.</summary>
    public override async Task OnConnectedAsync()
    {
        // Thrown here, the error closes the connection with its message and the web client stops retrying on the code.
        if (Context.UserIdentifier is not { } user || !connections.TryAcquire(user))
        {
            throw new HubException(
                $"{ErrorCodes.ConnectionLimitReached}: Bu hesapla açık canlı bağlantı sınırına ({options.Value.MaxConnectionsPerUser}) ulaşıldı. Başka bir sekmeyi kapatıp sayfayı yenile.");
        }

        Context.Items[CountedItem] = true;
        Context.Items[BudgetItem] = new HubCallBudget(options.Value, time);
        foreach (var feed in feeds.Current)
        {
            await Clients.Caller.SendAsync(LiveMethods.Status, feed.ToMessage());
        }

        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.RemoveConnection(Context.ConnectionId);
        if (Context.Items.ContainsKey(CountedItem) && Context.UserIdentifier is { } user)
        {
            connections.Release(user);
        }

        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>Over the budget the call is refused, but the connection and its subscriptions stay.</summary>
    private void SpendCall()
    {
        if (Context.Items[BudgetItem] is HubCallBudget budget && !budget.TryTake())
        {
            throw new HubException($"{ErrorCodes.RateLimited}: Çok sık abonelik isteği gönderildi; biraz sonra tekrar dene.");
        }
    }

    private async Task<(InstrumentRef Instrument, List<string> Keys)> ResolveAsync(Guid instrumentId, string[] channels, string? interval)
    {
        var instruments = await directory.GetAsync(Context.ConnectionAborted);
        if (!instruments.TryGetValue(instrumentId, out var instrument))
        {
            throw new HubException($"{ErrorCodes.NotFound}: Bilinmeyen enstrüman.");
        }

        if (channels.Length == 0 || channels.Any(channel => channel is not (LiveChannels.Quote or LiveChannels.Bar)))
        {
            throw new HubException($"{ErrorCodes.ValidationFailed}: Kanal quote veya bar olmalı.");
        }

        if (channels.Contains(LiveChannels.Bar) && !BarIntervals.IsValid(interval))
        {
            throw new HubException($"{ErrorCodes.ValidationFailed}: Geçersiz periyot.");
        }

        var feed = selection.For(instrument.Market);
        var keys = channels.Distinct().Select(channel => channel == LiveChannels.Quote
            ? LiveChannels.QuoteGroup(feed, instrumentId)
            : LiveChannels.BarGroup(feed, instrumentId, interval!)).ToList();
        return (instrument, keys);
    }
}
