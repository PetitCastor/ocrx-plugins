namespace ItemTrackerPlugin.Window;

/// <summary>
/// What the window's Settings tab is busy with and the last thing each of its actions reported. A
/// note is null until its action has run once; <c>Error</c> marks one that failed. <c>SavedRequest</c> is
/// the page's number for the last save that ended, however it ended.
/// </summary>
internal sealed record SettingsActivity(
    bool Rebuilding = false,
    bool Rescanning = false,
    bool Refreshing = false,
    (string Text, bool Error)? LogsNote = null,
    (string Text, bool Error)? NamesNote = null,
    int? SavedRequest = null)
{
    public static SettingsActivity Idle { get; } = new();
}
