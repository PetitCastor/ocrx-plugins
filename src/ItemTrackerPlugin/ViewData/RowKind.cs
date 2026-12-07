namespace ItemTrackerPlugin.ViewData;

/// <summary>Which tab a row of the view belongs to.</summary>
internal enum RowKind
{
    Station,
    Arrival,
    Ship,
    Dropped,

    /// <summary>Stored in the gear on a body the player left when they died.</summary>
    LostAtDeath,
}
