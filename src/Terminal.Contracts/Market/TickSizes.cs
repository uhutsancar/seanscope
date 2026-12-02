namespace Terminal.Contracts.Market;

public sealed record TickRule(string Market, decimal From, decimal? To, decimal Tick);

/// <summary>plan-00 §5 table, read from market.tick_size_rules. Synthetic prices are snapped to it; orders never are.</summary>
public sealed class TickSizeTable(IReadOnlyList<TickRule> rules)
{
    public IReadOnlyList<TickRule> Rules { get; } = rules;

    public decimal TickFor(string market, decimal price)
    {
        TickRule? best = null;
        foreach (var rule in Rules)
        {
            if (rule.Market != market)
            {
                continue;
            }

            if (price >= rule.From && (rule.To is null || price <= rule.To))
            {
                return rule.Tick;
            }

            if (best is null || rule.From <= price)
            {
                best = rule;
            }
        }

        return best?.Tick ?? throw new InvalidOperationException($"No tick size rule for market {market}.");
    }

    public decimal Round(string market, decimal price)
    {
        var tick = TickFor(market, price);
        var rounded = Math.Round(price / tick, MidpointRounding.AwayFromZero) * tick;
        return Math.Max(tick, rounded);
    }

    /// <summary>A limit price is valid only as an exact multiple of its band's tick (plan-00 §5: never rounded).</summary>
    public bool IsOnTick(string market, decimal price) => price > 0 && price % TickFor(market, price) == 0;
}

public interface ITickSizeSource
{
    ValueTask<TickSizeTable> GetAsync(CancellationToken cancellationToken);
}
