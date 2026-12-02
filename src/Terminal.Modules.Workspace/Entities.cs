namespace Terminal.Modules.Workspace;

internal sealed class UserWorkspace
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Name { get; set; }
    public int Position { get; init; }
    public int LayoutSchemaVersion { get; set; }

    // Null until the first save: the client renders its default layout for an empty workspace.
    public string? Layout { get; set; }
    public long Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class Watchlist
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public required string Name { get; set; }
    public int Position { get; init; }
    public long Version { get; set; }
    public List<WatchlistItem> Items { get; init; } = [];
}

internal sealed class WatchlistItem
{
    public Guid WatchlistId { get; init; }
    public Guid InstrumentId { get; init; }
    public int Position { get; set; }
}
