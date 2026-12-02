namespace Terminal.Modules.Workspace;

// plan-00 §13. WatchlistsPerUser has no plan value and is a chosen default.
internal static class Limits
{
    public const int NameMaxLength = 40;
    public const int WorkspacesPerUser = 10;
    public const int WatchlistsPerUser = 20;
    public const int SymbolsPerWatchlist = 200;
    public const int PanelsPerWorkspace = 20;
    public const int LayoutMaxBytes = 256 * 1024;

    // Leaves room for the name and envelope; anything larger is refused before it is buffered.
    public const long RequestBodyMaxBytes = 512 * 1024;
}
