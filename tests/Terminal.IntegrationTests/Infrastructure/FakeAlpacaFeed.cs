using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>
/// The Alpaca stream protocol as far as the worker uses it: connected, auth, then subscribe/unsubscribe actions.
/// It records every connection, the most at once, and every symbol list the worker subscribed.
/// </summary>
public sealed class FakeAlpacaFeed(TimeProvider time, bool refuseWith406 = false)
{
    private readonly ConcurrentQueue<DateTimeOffset> attempts = new();
    private readonly ConcurrentQueue<(string Action, string[] Symbols)> actions = new();
    private readonly HashSet<string> subscribed = new(StringComparer.Ordinal);
    private int active;
    private int maxActive;
    private int authenticated;

    public IReadOnlyList<DateTimeOffset> Attempts => [.. attempts];
    public IReadOnlyList<(string Action, string[] Symbols)> Actions => [.. actions];
    public int Authenticated => Volatile.Read(ref authenticated);
    public int MaxActive => Volatile.Read(ref maxActive);

    public IReadOnlyCollection<string> Subscribed
    {
        get
        {
            lock (subscribed)
            {
                return [.. subscribed];
            }
        }
    }

    public async Task RunAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        attempts.Enqueue(time.GetUtcNow());
        await SendAsync(socket, """[{"T":"success","msg":"connected"}]""", cancellationToken);
        if (await ReceiveAsync(socket, cancellationToken) is null)
        {
            return;
        }

        if (refuseWith406)
        {
            await SendAsync(socket, """[{"T":"error","code":406,"msg":"connection limit exceeded"}]""", cancellationToken);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "", cancellationToken);
            return;
        }

        await SendAsync(socket, """[{"T":"success","msg":"authenticated"}]""", cancellationToken);
        Interlocked.Increment(ref authenticated);
        var now = Interlocked.Increment(ref active);
        InterlockedMax(ref maxActive, now);
        try
        {
            while (await ReceiveAsync(socket, cancellationToken) is { } message)
            {
                Record(message);
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
            // The worker went away mid-stream: that is the end of this connection, nothing to answer.
            lock (subscribed)
            {
                subscribed.Clear();
            }
        }
        finally
        {
            Interlocked.Decrement(ref active);
        }
    }

    private void Record(string message)
    {
        using var document = JsonDocument.Parse(message);
        var action = document.RootElement.GetProperty("action").GetString()!;
        var symbols = document.RootElement.GetProperty("trades").EnumerateArray().Select(s => s.GetString()!).ToArray();
        actions.Enqueue((action, symbols));
        lock (subscribed)
        {
            if (action == "subscribe")
            {
                subscribed.UnionWith(symbols);
            }
            else
            {
                subscribed.ExceptWith(symbols);
            }
        }
    }

    private static Task SendAsync(WebSocket socket, string text, CancellationToken cancellationToken) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, cancellationToken);

    private static async Task<string?> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        var result = await socket.ReceiveAsync(buffer, cancellationToken);
        return result.MessageType == WebSocketMessageType.Close ? null : Encoding.UTF8.GetString(buffer, 0, result.Count);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current && Interlocked.CompareExchange(ref target, value, current) is var seen && seen != current)
        {
            current = seen;
        }
    }
}

/// <summary>An API instance in live mode with its own budget scope, and signed-in sessions against it.</summary>
internal static class LiveApi
{
    private static int nextIp;

    public static TerminalApiFactory Create(ApiFixture api, string scope, string bistProvider, string usProvider) =>
        new(api.ConnectionString, api.Messaging, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Market:Mode"] = "live",
            ["Market:Bist:Provider"] = bistProvider,
            ["Market:Us:Provider"] = usProvider,
            ["Market:BudgetScope"] = scope,
        });

    public static async Task<CookieContainer> SignInAsync(TerminalApiFactory factory, TestUser user, bool register, CancellationToken cancellationToken)
    {
        var cookies = new CookieContainer();
        using var session = factory.CreateSession(NextIp(), cookies);
        using var response = register ? await session.RegisterAsync(user, cancellationToken) : await session.LoginAsync(user, cancellationToken);
        response.EnsureSuccessStatusCode();
        return cookies;
    }

    public static string NextIp()
    {
        var n = Interlocked.Increment(ref nextIp);
        return $"10.77.{n / 256}.{n % 256}";
    }
}
