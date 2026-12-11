namespace ItemTrackerPlugin.Window;

/// <summary>
/// What the window's Settings tab is busy with and the last thing each of its actions reported. A
/// note is null until its action has run once; <c>Error</c> marks one that failed. <c>SavedRequest</c> is
/// the page's number for the last save that ended, however it ended. <c>LastReset</c> is the newest character
/// reset the log folder shows, whatever the wipe date, null until one is found; <c>FindingReset</c> is set while
/// it is being looked for.
/// </summary>
internal sealed record SettingsActivity(
    bool Rebuilding = false,
    bool Rescanning = false,
    bool Refreshing = false,
    (string Text, bool Error)? LogsNote = null,
    (string Text, bool Error)? NamesNote = null,
    int? SavedRequest = null,
    bool FindingReset = false,
    DateTimeOffset? LastReset = null)
{
    public static SettingsActivity Idle { get; } = new();
}
