using Microsoft.EntityFrameworkCore;
using Terminal.Contracts.Market;

namespace Terminal.Modules.MarketRead;

// Starting catalogue (plan-00 §4). Re-running keeps every existing id and only refreshes descriptive columns.
internal static class CatalogSeed
{
    private const string Lira = "TRY";
    private const string Dollar = "USD";

    // Reference prices only seed the synthetic feed (a plausible starting level); they are not market data.
    private static readonly (string Market, string Symbol, string Name, string Currency, decimal ReferencePrice)[] Rows =
    [
        (Markets.Bist, "THYAO", "Türk Hava Yolları A.O.", Lira, 312.75m),
        (Markets.Bist, "GARAN", "Türkiye Garanti Bankası A.Ş.", Lira, 128.40m),
        (Markets.Bist, "AKBNK", "Akbank T.A.Ş.", Lira, 68.35m),
        (Markets.Bist, "ASELS", "Aselsan Elektronik Sanayi ve Ticaret A.Ş.", Lira, 142.10m),
        (Markets.Bist, "BIMAS", "BİM Birleşik Mağazalar A.Ş.", Lira, 540.50m),
        (Markets.Bist, "EREGL", "Ereğli Demir ve Çelik Fabrikaları T.A.Ş.", Lira, 27.44m),
        (Markets.Bist, "KCHOL", "Koç Holding A.Ş.", Lira, 186.30m),
        (Markets.Bist, "SISE", "Türkiye Şişe ve Cam Fabrikaları A.Ş.", Lira, 39.12m),
        (Markets.Bist, "TUPRS", "Tüpraş-Türkiye Petrol Rafinerileri A.Ş.", Lira, 165.60m),
        (Markets.Bist, "FROTO", "Ford Otomotiv Sanayi A.Ş.", Lira, 1020m),
        (Markets.Bist, "SAHOL", "Hacı Ömer Sabancı Holding A.Ş.", Lira, 92.15m),
        (Markets.Bist, "YKBNK", "Yapı ve Kredi Bankası A.Ş.", Lira, 33.48m),
        (Markets.Bist, "ISCTR", "Türkiye İş Bankası A.Ş.", Lira, 14.22m),
        (Markets.Bist, "PGSUS", "Pegasus Hava Taşımacılığı A.Ş.", Lira, 245.20m),
        (Markets.Bist, "TCELL", "Turkcell İletişim Hizmetleri A.Ş.", Lira, 98.55m),
        (Markets.Bist, "TOASO", "Tofaş Türk Otomobil Fabrikası A.Ş.", Lira, 230.40m),
        (Markets.Bist, "KOZAL", "Koza Altın İşletmeleri A.Ş.", Lira, 22.18m),
        (Markets.Bist, "PETKM", "Petkim Petrokimya Holding A.Ş.", Lira, 21.46m),
        (Markets.Bist, "ARCLK", "Arçelik A.Ş.", Lira, 150.30m),
        (Markets.Bist, "ENKAI", "Enka İnşaat ve Sanayi A.Ş.", Lira, 62.85m),
        (Markets.Us, "AAPL", "Apple Inc.", Dollar, 231.18m),
        (Markets.Us, "MSFT", "Microsoft Corporation", Dollar, 422.90m),
        (Markets.Us, "NVDA", "NVIDIA Corporation", Dollar, 141.05m),
        (Markets.Us, "AMZN", "Amazon.com, Inc.", Dollar, 205.40m),
        (Markets.Us, "GOOGL", "Alphabet Inc. Class A", Dollar, 176.20m),
        (Markets.Us, "META", "Meta Platforms, Inc.", Dollar, 590.10m),
        (Markets.Us, "TSLA", "Tesla, Inc.", Dollar, 330.75m),
        (Markets.Us, "AMD", "Advanced Micro Devices, Inc.", Dollar, 125.30m),
        (Markets.Us, "NFLX", "Netflix, Inc.", Dollar, 880.50m),
        (Markets.Us, "JPM", "JPMorgan Chase & Co.", Dollar, 245.10m),
        (Markets.Us, "V", "Visa Inc.", Dollar, 315.20m),
        (Markets.Us, "KO", "The Coca-Cola Company", Dollar, 63.10m),
        (Markets.Us, "PEP", "PepsiCo, Inc.", Dollar, 148.30m),
        (Markets.Us, "INTC", "Intel Corporation", Dollar, 22.15m),
        (Markets.Us, "ORCL", "Oracle Corporation", Dollar, 175.40m),
        (Markets.Us, "CRM", "Salesforce, Inc.", Dollar, 330.60m),
        (Markets.Us, "DIS", "The Walt Disney Company", Dollar, 112.40m),
        (Markets.Us, "BA", "The Boeing Company", Dollar, 160.20m),
        (Markets.Us, "NKE", "NIKE, Inc.", Dollar, 76.30m),
        (Markets.Us, "UBER", "Uber Technologies, Inc.", Dollar, 72.10m),
    ];

    public static async Task<int> SeedAsync(MarketReadDb db, TimeProvider time, CancellationToken cancellationToken)
    {
        var changed = 0;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var (market, symbol, name, currency, referencePrice) in Rows)
        {
            var code = $"{market}:{symbol}";
            changed += await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO market.instruments (id, code, symbol, market, name, currency, reference_price, search_symbol, search_text)
                VALUES ({Guid.CreateVersion7(time.GetUtcNow())}, {code}, {symbol}, {market}, {name}, {currency}, {referencePrice},
                        {SearchKey.Normalize(symbol)}, {SearchKey.ForText(symbol, name)})
                ON CONFLICT (code) DO UPDATE
                SET name = excluded.name, currency = excluded.currency, reference_price = excluded.reference_price,
                    search_symbol = excluded.search_symbol, search_text = excluded.search_text
                WHERE (instruments.name, instruments.currency, instruments.reference_price, instruments.search_symbol, instruments.search_text)
                      IS DISTINCT FROM (excluded.name, excluded.currency, excluded.reference_price, excluded.search_symbol, excluded.search_text)
                """,
                cancellationToken);

            // Alpaca addresses US equities by their plain ticker; apinoktam is assumed to use the bare BIST code
            // (not yet checked against a real response).
            var provider = market == Markets.Us ? ProviderNames.Alpaca : ProviderNames.Apinoktam;
            changed += await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO market.provider_symbols (instrument_id, provider, symbol)
                SELECT id, {provider}, {symbol} FROM market.instruments WHERE code = {code}
                ON CONFLICT (instrument_id, provider) DO NOTHING
                """,
                cancellationToken);
        }

        changed += await SeedTickRulesAsync(db, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return changed;
    }

    // plan-00 §5. The BIST table still needs operator confirmation against the Borsa İstanbul procedure.
    private static readonly (string Market, decimal From, decimal? To, decimal Tick)[] TickRules =
    [
        (Markets.Bist, 0.01m, 19.99m, 0.01m),
        (Markets.Bist, 20.00m, 49.98m, 0.02m),
        (Markets.Bist, 50.00m, 99.95m, 0.05m),
        (Markets.Bist, 100.00m, 249.90m, 0.10m),
        (Markets.Bist, 250.00m, 499.75m, 0.25m),
        (Markets.Bist, 500.00m, 999.50m, 0.50m),
        (Markets.Bist, 1000.00m, 2499.00m, 1.00m),
        (Markets.Bist, 2500.00m, null, 2.50m),
        (Markets.Us, 0m, 0.9999m, 0.0001m),
        (Markets.Us, 1.00m, null, 0.01m),
    ];

    private static async Task<int> SeedTickRulesAsync(MarketReadDb db, CancellationToken cancellationToken)
    {
        var changed = 0;
        foreach (var (market, from, to, tick) in TickRules)
        {
            changed += await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO market.tick_size_rules (market, price_from, price_to, tick)
                VALUES ({market}, {from}, {to}, {tick})
                ON CONFLICT (market, price_from) DO UPDATE SET price_to = excluded.price_to, tick = excluded.tick
                WHERE (tick_size_rules.price_to, tick_size_rules.tick) IS DISTINCT FROM (excluded.price_to, excluded.tick)
                """,
                cancellationToken);
        }

        return changed;
    }
}
