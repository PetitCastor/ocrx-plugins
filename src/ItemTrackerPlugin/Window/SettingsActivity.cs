namespace ItemTrackerPlugin.Window;

/// <summary>
/// What the window's Settings tab is busy with and the last thing each of its actions reported. A
/// note is null until its action has run once; <c>Error</c> marks one that failed. <c>SavedRequest</c> is
/// the page's number for the last save that ended, however it ended. <c>LastReset</c> is the newest character
/// patch reset the log folder in effect shows, whatever the wipe date, null until one is found; <c>FindingReset</c>
/// is set while it is being looked for, and <c>ResetSearchFailed</c> when the last search could not read the folder.
/// </summary>
internal sealed record SettingsActivity(
    bool Rebuilding = false,
    bool Rescanning = false,
    bool Refreshing = false,
    (string Text, bool Error)? LogsNote = null,
    (string Text, bool Error)? NamesNote = null,
    int? SavedRequest = null,
    bool FindingReset = false,
    DateTimeOffset? LastReset = null,
    bool ResetSearchFailed = false)
{
    public static SettingsActivity Idle { get; } = new();
}
