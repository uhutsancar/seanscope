using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using StackExchange.Redis;
using Terminal.Contracts.Market;
using Terminal.Hosting;
using Terminal.Modules.MarketRead;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.PaperTrading.Data;
using Terminal.Modules.PaperTrading.Fills;
using Terminal.Modules.PaperTrading.Jobs;

namespace Terminal.IntegrationTests.Infrastructure;

internal sealed record PaperUser(ApiSession Session, Guid AccountId) : IDisposable
{
    public void Dispose() => Session.Dispose();
}

/// <summary>
/// Helpers for the paper-trading acceptance tests. Each test class trades its own instruments, so a quote fed to
/// the fill processor by one class can never fill another class's orders.
/// </summary>
internal sealed class PaperKit(ApiFixture api)
{
    public const string OrdersPath = "/api/paper/orders";

    public IServiceProvider Services => api.Factory.Services;

    public async Task<PaperUser> CreateUserAsync(CancellationToken cancellationToken)
    {
        var session = await api.CreateSignedInSessionAsync(cancellationToken);
        var account = await session.GetJsonAsync<AccountResponse>("/api/paper/account", cancellationToken);
        return new PaperUser(session, account.Id);
    }

    public async Task<InstrumentRef> InstrumentAsync(string code, CancellationToken cancellationToken)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MarketReadDb>().Instruments.AsNoTracking()
            .Where(i => i.Code == code)
            .Select(i => new InstrumentRef(i.Id, i.Code, i.Symbol, i.Market, i.Name, i.Currency))
            .SingleAsync(cancellationToken);
    }

    public static object Limit(InstrumentRef instrument, string side, decimal quantity, decimal price, string tif = "day") =>
        new { instrumentId = instrument.Id, side, type = "limit", tif, quantity, limitPrice = price };

    public static Task<HttpResponseMessage> PlaceAsync(PaperUser user, Guid key, object body, CancellationToken cancellationToken, bool dropResponse = false)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Idempotency-Key"] = key.ToString() };
        if (dropResponse)
        {
            headers[DropResponseOnHeader.Header] = "1";
        }

        return user.Session.PostAsync(OrdersPath, body, headers, cancellationToken);
    }

    public static async Task<OrderResponse> PlaceAcceptedAsync(PaperUser user, object body, CancellationToken cancellationToken)
    {
        using var response = await PlaceAsync(user, Guid.NewGuid(), body, cancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(cancellationToken));
        return (await response.Content.ReadFromJsonAsync<OrderResponse>(cancellationToken))!;
    }

    public static Task<HttpResponseMessage> CancelAsync(PaperUser user, Guid orderId, CancellationToken cancellationToken) =>
        user.Session.PostAsync($"{OrdersPath}/{orderId}/cancel", body: null, cancellationToken);

    public static MarketEvent Quote(Guid instrumentId, decimal bid, decimal ask, decimal? size, DateTimeOffset at, string feed = Feeds.Synthetic)
    {
        var eventId = Guid.CreateVersion7(at);
        return new MarketEvent
        {
            EventId = eventId,
            EventType = MarketEventType.Quote,
            InstrumentId = instrumentId,
            Source = "test",
            Feed = feed,
            ExchangeTime = at,
            ReceivedAt = at,
            ProviderSequence = at.ToUnixTimeMilliseconds(),
            Bid = bid,
            BidSize = size,
            Ask = ask,
            AskSize = size,
            CorrelationId = eventId,
        };
    }

    public Task<int> FillAsync(MarketEvent quote, CancellationToken cancellationToken) =>
        Services.GetRequiredService<FillProcessor>().ProcessAsync(quote, cancellationToken);

    /// <summary>The worker's quote cache layout, which market orders are priced from; a sequence above anything it wrote lets this quote win.</summary>
    public async Task WriteCachedQuoteAsync(Guid instrumentId, DateTimeOffset asOf, decimal bid = 99.9m, decimal ask = 100m)
    {
        var redis = Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        await SequencedHash.SetIfNewerAsync(
            redis,
            RedisKeys.Quote(Feeds.Synthetic, instrumentId),
            DateTimeOffset.UtcNow.Ticks,
            new HashEntry("bid", bid.ToString(CultureInfo.InvariantCulture)),
            new HashEntry("ask", ask.ToString(CultureInfo.InvariantCulture)),
            new HashEntry("asOf", asOf.ToUnixTimeMilliseconds()));
    }

    public async Task<T> ReadAsync<T>(Func<PaperDb, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<PaperDb>());
    }

    public Task<CashBalance> BalanceAsync(Guid accountId, string currency) =>
        ReadAsync(db => db.CashBalances.AsNoTracking().SingleAsync(b => b.AccountId == accountId && b.Currency == currency));

    public Task<PaperOrder> OrderAsync(Guid orderId) => ReadAsync(db => db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId));

    public Task<List<LedgerEntry>> LedgerAsync(Guid orderId) =>
        ReadAsync(db => db.Ledger.AsNoTracking().Where(l => l.OrderId == orderId).OrderBy(l => l.Id).ToListAsync());

    public async Task<IReadOnlyList<Mismatch>> ReconcileAsync(params Guid[] accountIds)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Reconciler>().RunAsync(accountIds, CancellationToken.None);
    }

    public async Task ShouldReconcileAsync(params Guid[] accountIds) => (await ReconcileAsync(accountIds)).ShouldBeEmpty();

    /// <summary>Forgets every scheduled pass, so the next one is a database's first (and full) pass.</summary>
    public Task ResetScheduledReconciliationAsync() => ReadAsync(db => db.JobWatermarks
        .Where(w => w.Name == Reconciler.WatermarkName || w.Name == Reconciler.FullPassWatermarkName)
        .ExecuteDeleteAsync());

    public async Task<IReadOnlyList<Mismatch>?> RunScheduledReconciliationAsync(DateTimeOffset now, TimeSpan minGap)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Reconciler>().RunScheduledAsync(now, minGap, CancellationToken.None);
    }
}
