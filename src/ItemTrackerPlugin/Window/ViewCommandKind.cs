namespace ItemTrackerPlugin.Window;

/// <summary>What the window's Settings tab can ask the plugin to do; see <see cref="ViewCommand"/>.</summary>
internal enum ViewCommandKind
{
    /// <summary>Save the log folder and the inception date, then rebuild the ledger from the logs.</summary>
    SaveLogSource,

    /// <summary>Save whether the window opens when the plugin starts.</summary>
    SetOpenAtStartup,

    /// <summary>Save the window theme and recolour the window.</summary>
    SetTheme,

    /// <summary>Download the item and place names from the wiki again.</summary>
    RefreshWiki,

    /// <summary>Read the logs now instead of waiting for the next change.</summary>
    RescanLogs,

    /// <summary>Open a folder picker for the log folder; the window answers the page itself.</summary>
    BrowseLogDir,
}
