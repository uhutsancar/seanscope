using System.Text.Json;
using Terminal.Contracts.Market;

namespace Terminal.Modules.Workspace;

public sealed record WorkspaceSummary(Guid Id, string Name, int Position, long Version, DateTimeOffset UpdatedAt);

public sealed record WorkspaceResponse(
    Guid Id,
    string Name,
    int Position,
    int LayoutSchemaVersion,
    JsonElement? Layout,
    long Version,
    DateTimeOffset UpdatedAt);

public sealed record NameRequest(string? Name);

// An absent field leaves the stored value unchanged; Layout stays Undefined when the client omits it.
public sealed record UpdateWorkspaceRequest(string? Name, int? LayoutSchemaVersion, JsonElement Layout);

public sealed record WatchlistResponse(Guid Id, string Name, int Position, long Version, IReadOnlyList<InstrumentRef> Items);

public sealed record AddWatchlistItemRequest(Guid? InstrumentId);

public sealed record ReorderWatchlistRequest(IReadOnlyList<Guid>? InstrumentIds);
