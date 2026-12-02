using Shouldly;
using Terminal.Hosting;
using Xunit;

namespace Terminal.UnitTests;

public sealed class OutboundAllowlistTests
{
    // Spelled in pieces so this file never carries the forbidden hosts it guards against.
    private static readonly string[] BrokerageHosts = ["api." + "alpaca.markets", "paper-api." + "alpaca.markets"];
    private static readonly string[] ScannedFolders = ["src", Path.Combine("apps", "web", "src")];
    private static readonly string[] ScannedExtensions = [".cs", ".ts", ".tsx", ".json"];

    [Theory]
    [InlineData("https://data.alpaca.markets/v2/stocks/bars")]
    [InlineData("https://stream.data.alpaca.markets/v2/iex")]
    [InlineData("https://api.apinoktam.erenozdemir.com.tr/quotes")]
    public void Market_data_hosts_are_allowed(string url) => OutboundAllowlist.IsAllowed(new Uri(url)).ShouldBeTrue();

    [Fact]
    public async Task Brokerage_and_unknown_hosts_are_refused_before_sending()
    {
        using var invoker = new HttpMessageInvoker(new AllowlistHandler { InnerHandler = new NeverCalled() });
        foreach (var host in BrokerageHosts.Append("example.com"))
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{host}/v2/orders");
            await Should.ThrowAsync<OutboundHostRefusedException>(() => invoker.SendAsync(request, TestContext.Current.CancellationToken));
        }

        OutboundAllowlist.IsAllowed(new Uri("http://data.alpaca.markets/")).ShouldBeFalse();
        OutboundAllowlist.IsAllowed(new Uri("ws://stream.data.alpaca.markets/v2/iex")).ShouldBeFalse();
        OutboundAllowlist.IsAllowed(new Uri("wss://stream.data.alpaca.markets/v2/iex")).ShouldBeTrue();
        OutboundAllowlist.IsAllowed(new Uri("wss://paper-api.alpaca.markets/stream")).ShouldBeFalse();
    }

    [Fact]
    public void No_source_file_names_a_brokerage_order_host()
    {
        var root = RepositoryRoot();
        var offenders = ScannedFolders
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*", SearchOption.AllDirectories))
            .Where(path => ScannedExtensions.Contains(Path.GetExtension(path)) && !IsBuildOutput(path))
            .Where(path => BrokerageHosts.Any(host => File.ReadAllText(path).Contains(host, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        offenders.ShouldBeEmpty();
    }

    private static bool IsBuildOutput(string path) =>
        path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "node_modules" or "dist");

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Terminal.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (Terminal.slnx) not found.");
    }

    private sealed class NeverCalled : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The allowlist let a refused request through.");
    }
}
