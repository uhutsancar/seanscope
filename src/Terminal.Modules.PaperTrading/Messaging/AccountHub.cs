using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Terminal.Contracts.Identity;
using Terminal.Modules.PaperTrading.Accounts;

namespace Terminal.Modules.PaperTrading.Messaging;

/// <summary>What the browser receives: a hint to refetch, never the balance or the order itself (plan-04 §8).</summary>
public sealed record AccountChanged(Guid OrderId, string EventType, string Status);

/// <summary>
/// /hubs/account. The server puts each connection in its own account's group on connect; the hub has no method a
/// client could call to join any other group.
/// </summary>
[Authorize]
internal sealed class AccountHub(AccountOpener accounts) : Hub
{
    public const string ChangedMethod = "accountChanged";

    public static string GroupFor(Guid accountId) => $"acct:{accountId}";

    public override async Task OnConnectedAsync()
    {
        var accountId = await accounts.EnsureAsync(Context.User!.GetUserId(), Context.ConnectionAborted);
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(accountId), Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}
