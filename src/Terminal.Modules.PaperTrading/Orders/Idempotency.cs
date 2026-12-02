using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Terminal.Modules.PaperTrading.Data;

namespace Terminal.Modules.PaperTrading.Orders;

internal sealed record StoredResponse(int Status, string Body);

internal abstract record Claim
{
    public sealed record Owned : Claim;

    public sealed record Replay(StoredResponse Response) : Claim;

    public sealed record KeyReused : Claim;
}

/// <summary>
/// plan-04 §3: one row per (account, operation, key). The INSERT runs inside the operation's transaction, so a second
/// request with the same key waits on the unique index until the first commits, then reads the stored response.
/// </summary>
internal static class Idempotency
{
    public const string HeaderName = "Idempotency-Key";
    public const string PlaceOrder = "place_order";
    public const string CancelOrder = "cancel_order";
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    /// <summary>Null when the header is absent; false when it is there but not a UUID.</summary>
    public static bool TryRead(HttpRequest request, out Guid? key)
    {
        key = null;
        var value = request.Headers[HeaderName].ToString();
        if (value.Length == 0)
        {
            return true;
        }

        if (!Guid.TryParse(value, out var parsed))
        {
            return false;
        }

        key = parsed;
        return true;
    }

    public static async Task<Claim> ClaimAsync(
        PaperDb db,
        Guid accountId,
        string operation,
        Guid key,
        string requestHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var inserted = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO paper.idempotency_requests (account_id, operation, idempotency_key, request_hash, created_at)
            VALUES ({accountId}, {operation}, {key}, {requestHash}, {now})
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);
        if (inserted == 1)
        {
            return new Claim.Owned();
        }

        var existing = await db.IdempotencyRequests.AsNoTracking()
            .Where(r => r.AccountId == accountId && r.Operation == operation && r.IdempotencyKey == key)
            .Select(r => new { r.RequestHash, r.ResponseStatus, r.ResponseBody })
            .SingleAsync(cancellationToken);
        if (existing.RequestHash != requestHash)
        {
            return new Claim.KeyReused();
        }

        // The response is written in the same transaction as the claim, so a committed row always has one.
        return existing is { ResponseStatus: { } status, ResponseBody: { } body }
            ? new Claim.Replay(new StoredResponse(status, body))
            : throw new InvalidOperationException($"Idempotency record {key} was committed without a response.");
    }

    public static Task StoreAsync(PaperDb db, Guid accountId, string operation, Guid key, StoredResponse response, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync(
            $"""
            UPDATE paper.idempotency_requests
            SET response_status = {response.Status}, response_body = CAST({response.Body} AS jsonb)
            WHERE account_id = {accountId} AND operation = {operation} AND idempotency_key = {key}
            """,
            cancellationToken);
}
