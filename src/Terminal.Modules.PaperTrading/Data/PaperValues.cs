namespace Terminal.Modules.PaperTrading.Data;

internal static class OrderSides
{
    public const string Buy = "buy";
    public const string Sell = "sell";
}

internal static class OrderTypes
{
    public const string Market = "market";
    public const string Limit = "limit";
}

internal static class TimesInForce
{
    public const string Day = "day";
    public const string Gtc = "gtc";
}

internal static class OrderStatuses
{
    public const string Open = "open";
    public const string PartiallyFilled = "partially_filled";
    public const string Filled = "filled";
    public const string Canceled = "canceled";
    public const string Expired = "expired";
    public const string Rejected = "rejected";

    /// <summary>The partial indexes on paper.orders use exactly this predicate; queries repeat it to hit them.</summary>
    public const string OpenPredicate = "status IN ('open', 'partially_filled')";

    public static bool IsOpen(string status) => status is Open or PartiallyFilled;
}

internal static class LedgerKinds
{
    public const string InitialDeposit = "initial_deposit";
    public const string Reserve = "reserve";
    public const string Release = "release";
    public const string Trade = "trade";
    public const string Commission = "commission";
}

internal static class OrderEvents
{
    public const string Accepted = "OrderAccepted";
    public const string Rejected = "OrderRejected";
    public const string PartiallyFilled = "OrderPartiallyFilled";
    public const string Filled = "OrderFilled";
    public const string Canceled = "OrderCanceled";
    public const string Expired = "OrderExpired";
}
