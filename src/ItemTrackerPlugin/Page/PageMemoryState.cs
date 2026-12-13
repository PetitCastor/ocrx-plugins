namespace ItemTrackerPlugin.Page;

/// <summary>
/// What the page asked the plugin to remember between its openings: the place picked on the Locations
/// tab (a location id) and when the character reset whose notice the player closed happened. Null for
/// nothing picked or nothing closed. Opaque to the plugin, which only keeps and returns it.
/// </summary>
internal sealed record PageMemoryState(string? Place, string? ResetSeen)
{
    public static PageMemoryState Empty { get; } = new(null, null);
}
