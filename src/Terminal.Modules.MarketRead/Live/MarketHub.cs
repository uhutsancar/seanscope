using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Terminal.Contracts;
using Terminal.Contracts.Market;
using Terminal.Modules.MarketRead.MarketData;

namespace Terminal.Modules.MarketRead.Live;

/// <summary>/hubs/market (plan-03 §5). Only signed-in users connect; errors carry the plan-00 §10 code first.</summary>
[Authorize]
internal sealed class MarketHub(LiveSubscriptions subscriptions, InstrumentDirectory directory, FeedStatusMonitor feeds, MarketFeeds selection) : Hub
{
    public async Task<SubscribeResult> Subscribe(Guid instrumentId, string[] channels, string? interval)
    {
        var (instrument, keys) = await ResolveAsync(instrumentId, channels, interval);
        if (!subscriptions.Add(Context.ConnectionId, instrumentId, keys))
        {
            throw new HubException($"{ErrorCodes.ValidationFailed}: Bir bağlantı en fazla {LiveSubscriptions.MaxPerConnection} abonelik tutabilir.");
        }

        return new SubscribeResult(selection.For(instrument.Market), feeds.StatusFor(instrument.Market, null, instrumentId));
    }

    public async Task Unsubscribe(Guid instrumentId, string[] channels, string? interval)
    {
        var (_, keys) = await ResolveAsync(instrumentId, channels, interval);
        subscriptions.Remove(Context.ConnectionId, instrumentId, keys);
    }

    /// <summary>Status is otherwise broadcast only on change, so a new connection is told the current one first.</summary>
    public override async Task OnConnectedAsync()
    {
        foreach (var feed in feeds.Current)
        {
            await Clients.Caller.SendAsync(LiveMethods.Status, feed.ToMessage());
        }

        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.RemoveConnection(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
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
