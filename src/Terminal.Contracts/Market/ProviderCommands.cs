using System.Text.Json;
using System.Text.Json.Serialization;

namespace Terminal.Contracts.Market;

public static class ProviderNames
{
    public const string Synthetic = "synthetic";
    public const string Alpaca = "alpaca";
    public const string Apinoktam = "apinoktam";
}

public static class OpsTopics
{
    /// <summary>Commands from the API to the market worker.</summary>
    public const string Commands = "ops.commands.v1";
}

public enum OpsCommandKind
{
    [JsonStringEnumMemberName("apinoktam.refresh")]
    ApinoktamRefresh,

    [JsonStringEnumMemberName("alpaca.backfill")]
    AlpacaBackfill,
}

/// <summary>
/// Provider symbols, one interval (1m or 1d) and a UTC range [From, To). MaxPages, when set, caps the run below the
/// worker's own page limit: a user's request carries the estimate its quota counted, so it never spends more.
/// </summary>
public sealed record BackfillRequest(IReadOnlyList<string> Symbols, string Interval, DateTimeOffset From, DateTimeOffset To, int? MaxPages = null);

public sealed record OpsCommand
{
    public required Guid CommandId { get; init; }
    public required OpsCommandKind Kind { get; init; }

    /// <summary>The budget scope the command spends from; a worker only runs commands of its own scope.</summary>
    public required string Scope { get; init; }
    public required DateTimeOffset RequestedAt { get; init; }
    public Guid? RequestedBy { get; init; }
    public BackfillRequest? Backfill { get; init; }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true)]
[JsonSerializable(typeof(OpsCommand))]
public sealed partial class OpsJsonContext : JsonSerializerContext;
