namespace Terminal.Contracts;

public static class ErrorCodes
{
    public const string Unauthorized = "unauthorized";
    public const string ForbiddenResource = "forbidden_resource";
    public const string CsrfTokenInvalid = "csrf_token_invalid";
    public const string NotFound = "not_found";
    public const string ValidationFailed = "validation_failed";
    public const string WorkspaceVersionConflict = "workspace_version_conflict";

    /// <summary>A write lost a race with a concurrent request (a unique constraint refused it); reading again shows why.</summary>
    public const string Conflict = "conflict";
    public const string IdempotencyKeyReused = "idempotency_key_reused";
    public const string IdempotencyKeyMissing = "idempotency_key_missing";
    public const string InsufficientBuyingPower = "insufficient_buying_power";
    public const string InsufficientPosition = "insufficient_position";
    public const string InvalidTickSize = "invalid_tick_size";
    public const string MarketClosed = "market_closed";
    public const string NoFreshQuote = "no_fresh_quote";
    public const string PriceBeyondBuffer = "price_beyond_buffer";
    public const string OrderNotCancelable = "order_not_cancelable";
    public const string ProviderBudgetExhausted = "provider_budget_exhausted";
    public const string ProviderUnavailable = "provider_unavailable";
    public const string RateLimited = "rate_limited";
    public const string ConnectionLimitReached = "connection_limit_reached";
    public const string ServiceUnavailable = "service_unavailable";
    public const string InternalError = "internal_error";
}
