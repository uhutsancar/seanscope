using Microsoft.Extensions.Options;
using Terminal.Contracts.Market;

namespace Terminal.Modules.PaperTrading;

public sealed class PaperOptions
{
    public const string Section = "Paper";
    public const decimal MaxCommissionRate = 0.01m;
    private const int RateDecimals = 4;

    /// <summary>plan-00 §8 defaults: BIST 0.04 %, US none.</summary>
    public Dictionary<string, decimal> CommissionRates { get; init; } = new(StringComparer.Ordinal)
    {
        [Markets.Bist] = 0.0004m,
        [Markets.Us] = 0m,
    };

    public decimal CommissionRateFor(string market) =>
        CommissionRates.TryGetValue(market, out var rate) ? rate : throw new InvalidOperationException($"No commission rate for market {market}.");

    // At most four decimals keeps every reserve exact in numeric(28,8): a price has at most four decimals as well.
    internal static bool IsValidRate(decimal rate) =>
        rate >= 0 && rate <= MaxCommissionRate && rate == Math.Round(rate, RateDecimals);
}

internal sealed class PaperOptionsValidator : IValidateOptions<PaperOptions>
{
    public ValidateOptionsResult Validate(string? name, PaperOptions options)
    {
        string[] markets = [Markets.Bist, Markets.Us];
        var missing = markets.Where(market => !options.CommissionRates.ContainsKey(market)).ToList();
        if (missing.Count > 0)
        {
            return ValidateOptionsResult.Fail($"Paper:CommissionRates needs a rate for {string.Join(", ", missing)}.");
        }

        return options.CommissionRates.Values.All(PaperOptions.IsValidRate)
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"Paper:CommissionRates must be between 0 and {PaperOptions.MaxCommissionRate} with at most four decimals.");
    }
}

public sealed class FillEngineOptions
{
    public const string Section = "Paper:FillEngine";

    /// <summary>Off only in tests that drive fills by hand.</summary>
    public bool Enabled { get; init; } = true;

    public string GroupId { get; init; } = "paper-fill-engine";
}

/// <summary>plan-00 §6/§12: the same switch the worker reads; with it on, both markets count as open around the clock.</summary>
public sealed class SessionOptions
{
    public const string Section = "Synthetic";

    public bool AlwaysOpen { get; init; } = true;
}

internal sealed class MarketSessions(IOptions<SessionOptions> options)
{
    private readonly MarketCalendar bist = MarketCalendar.For(Markets.Bist, options.Value.AlwaysOpen);
    private readonly MarketCalendar us = MarketCalendar.For(Markets.Us, options.Value.AlwaysOpen);

    public MarketCalendar For(string market) => market switch
    {
        Markets.Bist => bist,
        Markets.Us => us,
        _ => throw new ArgumentOutOfRangeException(nameof(market), market, "Unknown market."),
    };
}
