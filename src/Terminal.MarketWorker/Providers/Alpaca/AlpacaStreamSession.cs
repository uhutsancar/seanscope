using System.Buffers;
using System.Net.WebSockets;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.MarketWorker.Catalog;
using Terminal.MarketWorker.Kafka;

namespace Terminal.MarketWorker.Providers.Alpaca;

/// <summary>
/// One stream connection: connect, authenticate, then receive while every 2 s the upstream subscriptions follow the
/// API instances' demand (subs:us): at most MaxLiveSymbols symbols, one upstream subscription however many panels
/// watch a symbol, dropped after 60 s without a watcher. Trades and quotes go to their topics as common envelopes;
/// b/u/d bars go to market.bars.v1 as raw provider bars for the applier.
/// </summary>
internal sealed partial class AlpacaStreamSession(
    IHttpMessageHandlerFactory handlers,
    WorkerCatalog catalog,
    IConnectionMultiplexer redis,
    MarketProducer producer,
    ProviderMetrics metrics,
    AlpacaOptions options,
    TimeProvider time,
    ILogger logger,
    PostgresLock leader) : IAsyncDisposable
{
    private const string Source = "alpaca";
    private const int MaxFrameBytes = 1024 * 1024;
    private const int ReceiveChunkBytes = 16 * 1024;
    private static readonly TimeSpan SyncInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DemandWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DemandRetention = TimeSpan.FromHours(1);
    private static readonly TimeSpan LiveSetTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SymbolReloadInterval = TimeSpan.FromMinutes(1);

    // A half-open TCP connection (a NAT that dropped it, a server that vanished) never closes on its own, so a receive
    // could wait forever while this worker keeps the leader lock and live US data silently stops. A ping that gets no
    // pong in time aborts the socket and the session reconnects.
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan KeepAliveTimeout = TimeSpan.FromSeconds(15);
    private static readonly MarketCalendar Us = MarketCalendar.For(Markets.Us, alwaysOpen: false);

    private readonly ClientWebSocket socket = new();
    private readonly MemoryStream frame = new();
    private readonly HashSet<string> subscribed = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, AdapterInstrument> symbols = new Dictionary<string, AdapterInstrument>();
    private Dictionary<Guid, string> symbolOf = [];
    private DateTimeOffset symbolsLoadedAt;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using (var invoker = new HttpMessageInvoker(handlers.CreateHandler(ProviderClients.AlpacaStream), disposeHandler: false))
        {
            metrics.CountStreamConnect(ProviderNames.Alpaca, "attempt");
            socket.Options.KeepAliveInterval = KeepAliveInterval;
            socket.Options.KeepAliveTimeout = KeepAliveTimeout;
            await socket.ConnectAsync(ProviderClients.AlpacaStreamUri, invoker, cancellationToken);
        }

        await ExpectAsync("connected", cancellationToken);
        await SendAsync(AlpacaStreamProtocol.Auth(options.KeyId, options.SecretKey), cancellationToken);
        await ExpectAsync("authenticated", cancellationToken);
        metrics.CountStreamConnect(ProviderNames.Alpaca, "connected");
        await LoadSymbolsAsync(cancellationToken);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var receiving = ReceiveLoopAsync(stop.Token);
        var syncing = SyncLoopAsync(stop.Token);
        var finished = await Task.WhenAny(receiving, syncing);
        await stop.CancelAsync();
        try
        {
            await Task.WhenAll(receiving, syncing);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The other loop was stopped on purpose; the one that finished first says how the session ended.
            await finished;
        }
    }

    public ValueTask DisposeAsync()
    {
        socket.Dispose();
        frame.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task ExpectAsync(string expected, CancellationToken cancellationToken)
    {
        while (true)
        {
            var messages = await ReceiveAsync(cancellationToken) ?? throw new StreamProtocolException($"closed before '{expected}'");
            foreach (var control in messages.OfType<StreamControl>())
            {
                if (control is { Type: "success" } && control.Text == expected)
                {
                    return;
                }

                if (control is { Type: "error" })
                {
                    throw control.Code == AlpacaStreamProtocol.ConnectionLimitExceeded
                        ? new ConnectionLimitException()
                        : new StreamProtocolException($"stream error {control.Code}: {control.Text}");
                }
            }
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        while (await ReceiveAsync(cancellationToken) is { } messages)
        {
            foreach (var message in messages)
            {
                await HandleAsync(message, cancellationToken);
            }
        }
    }

    private async Task<List<StreamMessage>?> ReceiveAsync(CancellationToken cancellationToken)
    {
        frame.SetLength(0);
        var chunk = ArrayPool<byte>.Shared.Rent(ReceiveChunkBytes);
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(chunk.AsMemory(), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                frame.Write(chunk, 0, result.Count);
                if (frame.Length > MaxFrameBytes)
                {
                    throw new StreamProtocolException("stream frame above 1 MB");
                }

                if (result.EndOfMessage)
                {
                    return AlpacaStreamProtocol.Parse(frame.GetBuffer().AsMemory(0, (int)frame.Length));
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private async Task HandleAsync(StreamMessage message, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        switch (message)
        {
            case StreamTrade trade when symbols.TryGetValue(trade.Symbol, out var instrument):
                producer.Enqueue(MarketTopics.Trades, Envelope(MarketEventType.Trade, instrument, trade.Time, now) with
                {
                    ProviderTradeId = trade.TradeId,
                    Price = trade.Price,
                    Quantity = trade.Size,
                });
                break;
            case StreamQuote quote when symbols.TryGetValue(quote.Symbol, out var instrument):
                producer.Enqueue(MarketTopics.Quotes, Envelope(MarketEventType.Quote, instrument, quote.Time, now) with
                {
                    Bid = quote.Bid,
                    BidSize = quote.BidSize,
                    Ask = quote.Ask,
                    AskSize = quote.AskSize,
                });
                break;
            case StreamBar bar when symbols.TryGetValue(bar.Symbol, out var instrument):
                await producer.PublishBarsAsync([RawBar(bar, instrument, now)], cancellationToken);
                break;
            case StreamControl { Type: "error" } error:
                LogStreamError(logger, error.Code ?? 0, error.Text ?? "");
                break;
        }
    }

    private async Task SyncLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(SyncInterval, time);
        do
        {
            if (!await leader.IsHeldAsync(cancellationToken))
            {
                throw new LeadershipLostException();
            }

            await SyncAsync(cancellationToken);
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private async Task SyncAsync(CancellationToken cancellationToken)
    {
        var database = redis.GetDatabase();
        var now = time.GetUtcNow();
        await database.SortedSetRemoveRangeByScoreAsync(RedisKeys.UsDemand, double.NegativeInfinity, (now - DemandRetention).ToUnixTimeMilliseconds());
        var members = await database.SortedSetRangeByScoreAsync(RedisKeys.UsDemand, (now - DemandWindow).ToUnixTimeMilliseconds());
        if (now - symbolsLoadedAt >= SymbolReloadInterval
            && members.Any(member => Guid.TryParse(member.ToString(), out var id) && !symbolOf.ContainsKey(id)))
        {
            // A catalogue instrument added after the session started; the map is reloaded at most once a minute.
            await LoadSymbolsAsync(cancellationToken);
        }

        var demanded = members
            .Select(member => Guid.TryParse(member.ToString(), out var id) && symbolOf.TryGetValue(id, out var symbol) ? symbol : null)
            .OfType<string>();
        var plan = StreamSubscriptions.Plan(subscribed, demanded, options.MaxLiveSymbols);
        if (plan.Remove.Count > 0)
        {
            await SendAsync(AlpacaStreamProtocol.Subscription("unsubscribe", plan.Remove), cancellationToken);
            subscribed.ExceptWith(plan.Remove);
        }

        if (plan.Add.Count > 0)
        {
            await SendAsync(AlpacaStreamProtocol.Subscription("subscribe", plan.Add), cancellationToken);
            subscribed.UnionWith(plan.Add);
        }

        await PublishLiveSetAsync(database, now);
    }

    private async Task LoadSymbolsAsync(CancellationToken cancellationToken)
    {
        symbols = await catalog.ProviderSymbolsAsync(ProviderNames.Alpaca, cancellationToken);
        symbolOf = symbols.ToDictionary(pair => pair.Value.InstrumentId, pair => pair.Key);
        symbolsLoadedAt = time.GetUtcNow();
    }

    private async Task PublishLiveSetAsync(IDatabase database, DateTimeOffset now)
    {
        var liveKey = RedisKeys.LiveSymbols(Feeds.AlpacaIex);
        var open = Us.IsOpen(now);
        var transaction = database.CreateTransaction();
        _ = transaction.KeyDeleteAsync(liveKey);
        // A symbol taken out of the catalogue since it was subscribed has no instrument any more; it is left out here
        // and unsubscribed by the next plan instead of failing the session.
        var live = subscribed
            .Select(symbol => symbols.TryGetValue(symbol, out var instrument) ? (RedisValue)instrument.InstrumentId.ToString() : RedisValue.Null)
            .Where(value => !value.IsNull)
            .ToArray();
        if (live.Length > 0)
        {
            _ = transaction.SetAddAsync(liveKey, live);
            _ = transaction.KeyExpireAsync(liveKey, LiveSetTtl);
        }

        _ = transaction.HashSetAsync(RedisKeys.FeedStatus(Feeds.AlpacaIex),
        [
            new HashEntry(FeedStatusFields.Status, open ? "live" : "closed"),
            new HashEntry(FeedStatusFields.HeartbeatAt, now.ToUnixTimeMilliseconds()),
            new HashEntry(FeedStatusFields.OpenMarkets, open ? Markets.Us : ""),
            new HashEntry(FeedStatusFields.LiveSymbols, subscribed.Count),
            new HashEntry(FeedStatusFields.LiveLimit, options.MaxLiveSymbols),
        ]);
        await transaction.ExecuteAsync();
    }

    private Task SendAsync(byte[] message, CancellationToken cancellationToken) =>
        socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

    private static MarketEvent Envelope(MarketEventType type, AdapterInstrument instrument, DateTimeOffset exchangeTime, DateTimeOffset now) => new()
    {
        EventId = Guid.CreateVersion7(now),
        EventType = type,
        InstrumentId = instrument.InstrumentId,
        Source = Source,
        Feed = Feeds.AlpacaIex,
        ExchangeTime = exchangeTime,
        ReceivedAt = now,
        ProviderSequence = (exchangeTime.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (TimeSpan.TicksPerMillisecond / 1000),
        CorrelationId = Guid.CreateVersion7(now),
    };

    private static BarEvent RawBar(StreamBar bar, AdapterInstrument instrument, DateTimeOffset now)
    {
        var daily = bar.Kind == "d";
        var session = Us.SessionDate(bar.Time);
        return new BarEvent
        {
            EventId = Guid.CreateVersion7(now),
            EventType = bar.Kind == "u" ? MarketEventType.BarRevised : MarketEventType.Bar,
            InstrumentId = instrument.InstrumentId,
            Feed = Feeds.AlpacaIex,
            Interval = daily ? BarIntervals.OneDay : BarIntervals.OneMinute,
            BucketStart = daily ? Us.SessionOpen(session) : bar.Time,
            Open = bar.Open,
            High = bar.High,
            Low = bar.Low,
            Close = bar.Close,
            Volume = bar.Volume,
            TradeCount = bar.TradeCount,
            Revision = 0,
            Source = BarSources.ProviderRaw,
            SessionDate = session,
            IsFinal = !daily,
            Seq = 0,
        };
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "alpaca stream error {Code}: {Message}")]
    private static partial void LogStreamError(ILogger logger, int code, string message);
}
