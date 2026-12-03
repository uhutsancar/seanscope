using System.Net;
using System.Net.Sockets;
using Testcontainers.Redis;

namespace Terminal.IntegrationTests.Infrastructure;

/// <summary>Test Redis containers run with the eviction and persistence settings of infra/messaging/compose.yaml.</summary>
internal static class TestRedis
{
    public const string Image = "redis:8.12.0-alpine";
    public const string MaxMemory = "512mb";

    public static RedisBuilder Builder() => new RedisBuilder(Image)
        .WithCommand("--appendonly", "yes", "--appendfsync", "everysec", "--maxmemory", MaxMemory, "--maxmemory-policy", "noeviction");

    /// <summary>A stopped and started container gets a new random port; a fixed one lets clients reconnect to it.</summary>
    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
