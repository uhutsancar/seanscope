using System.ComponentModel.DataAnnotations;
using Terminal.Contracts.Market;

namespace Terminal.MarketWorker.Providers;

public sealed class ApinoktamOptions
{
    public const string Section = "Apinoktam";
    public static readonly TimeSpan MinPollInterval = TimeSpan.FromMinutes(5);

    /// <summary>Secret: environment, user-secrets or the git-ignored .env only.</summary>
    public string ApiKey { get; init; } = "";

    public bool AutoPolling { get; init; }

    public TimeSpan PollInterval { get; init; } = MinPollInterval;

    /// <summary>plan-05 §3: a new call is made only after this long since the last successful one.</summary>
    public TimeSpan MinRefreshSpacing { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A refresh that finds another one running waits this long for it instead of calling the provider.</summary>
    public TimeSpan CoalesceWait { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>After 429 or exhausted credits nothing is sent for this long.</summary>
    public TimeSpan CircuitOpenFor { get; init; } = TimeSpan.FromMinutes(15);
}

public sealed class AlpacaOptions
{
    public const string Section = "Alpaca";
    public const string IexFeed = "iex";

    public string KeyId { get; init; } = "";

    public string SecretKey { get; init; } = "";

    [AllowedValues(IexFeed, ErrorMessage = "Only Alpaca:Feed=iex is supported (plan-05 §4).")]
    public string Feed { get; init; } = IexFeed;

    [Range(1, 50)]
    public int MaxPagesPerBackfill { get; init; } = BackfillRanges.DefaultMaxPages;

    [Range(1, 30)]
    public int MaxLiveSymbols { get; init; } = 30;
}
