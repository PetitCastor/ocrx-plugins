namespace ItemTrackerPlugin.Ingest;

/// <summary>
/// <c>&lt;Query Inventory&gt; Request[16] Inventory[204821708183:Location:2263490509]</c> — the
/// station inventory the game fetches right after a <see cref="LocationNamed"/>, within the same
/// fraction of a second. It is the id half of that name, written beside it whatever time has
/// passed since the player arrived.
/// </summary>
public sealed record LocationQueried(
    DateTimeOffset Timestamp,
    string LocationId) : InventoryEvent(Timestamp);
