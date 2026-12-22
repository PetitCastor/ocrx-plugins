namespace ItemTrackerPlugin.Naming;

/// <summary>
/// What the player calls the region an asset zone is part of. Only the regions seen in the logs are here;
/// any other zone names nothing, and the place is shown as it was without it.
/// </summary>
public static class DeathZones
{
    /// <summary>Zone name prefixes, and the region as the game and the wiki name it.</summary>
    private static readonly (string Prefix, string Label)[] Regions =
    [
        ("keeger_segment_", "Keeger Belt (Nyx)"),
        ("glaciemring_segment_", "Glaciem Ring (Nyx)"),
    ];

    /// <summary>"Keeger Belt (Nyx)" for "keeger_segment_mission_genrl_001_012", or null for a zone not on record.</summary>
    public static string? RegionOf(string zone) =>
        Regions.FirstOrDefault(r => zone.StartsWith(r.Prefix, StringComparison.OrdinalIgnoreCase)).Label;
}
