using ItemTrackerPlugin.Naming;

namespace ItemTrackerPlugin.Page;

/// <summary>
/// What <see cref="PageSettings"/> drives, as delegates: the plugin wires them to the running tracker,
/// and tests to stubs, so the tab's logic is checked without a store, a log folder or the network.
/// </summary>
internal sealed class PageSettingsBackend
{
    /// <summary>Saves the log folder and inception date, then wipes and re-reads the logs.</summary>
    public required Func<string, DateOnly?, CancellationToken, Task> ApplyLogSource { get; init; }

    /// <summary>One ingest pass, returning when it has finished.</summary>
    public required Func<CancellationToken, Task> Rescan { get; init; }

    /// <summary>Item names, then place names, then a rebuild; each failure is returned, not thrown.</summary>
    public required Func<CancellationToken, Task<IReadOnlyList<WikiRefreshCallerPipeline.Failure>>> RefreshWiki { get; init; }

    /// <summary>When the item names and the place list were last downloaded, null for never.</summary>
    public required Func<(DateTimeOffset? Items, DateTimeOffset? Places)> WikiTimes { get; init; }

    /// <summary>A value in effect changed: the engine's Settings panel should show it.</summary>
    public required Action SettingsChanged { get; init; }

    /// <summary>The log folder may have changed: anything read from the old one is stale.</summary>
    public required Action LogSourceChanged { get; init; }

    /// <summary>When the newest character reset in a log folder happened, whatever the wipe date; null for none.
    /// Reads files, so it is called off the page's message queue.</summary>
    public required Func<string, CancellationToken, DateTimeOffset?> FindLastReset { get; init; }
}
