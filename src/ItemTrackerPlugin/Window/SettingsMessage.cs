using System.Globalization;
using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;

namespace ItemTrackerPlugin.Window;

/// <summary>
/// What the window's Settings tab shows: the values in effect, when the wiki names were last
/// downloaded, and what the tab's actions are doing. Sent as <c>{ "type": "ocrx:view-settings",
/// "data": ... }</c> beside the view document, on its own, so a settings change never rebuilds the
/// ledger view and a ledger change never resets what is being typed in the tab.
/// </summary>
internal static class SettingsMessage
{
    internal const string Type = "ocrx:view-settings";

    /// <summary>The answer to a folder picker; the page fills its field and saves nothing yet.</summary>
    internal const string FolderPickedType = "ocrx:folder-picked";

    internal const string DateFormat = "yyyy-MM-dd";

    public static string From(
        TrackerOptions options, string defaultLogDir, DateTimeOffset? itemsAt, DateTimeOffset? placesAt,
        SettingsActivity activity)
    {
        var themes = new JsonArray();
        foreach (var option in WindowThemes.Options)
            themes.Add(new JsonObject { ["value"] = option.Value, ["label"] = option.Label });

        var data = new JsonObject
        {
            ["logDir"] = options.LogDir,
            ["defaultLogDir"] = defaultLogDir,
            ["inceptionDate"] = options.InceptionDate?.ToString(DateFormat, CultureInfo.InvariantCulture) ?? "",
            ["openAtStartup"] = options.OpenAtStartup,
            ["theme"] = WindowThemes.Format(options.Theme),
            ["themes"] = themes,
            ["wiki"] = new JsonObject { ["items"] = Time(itemsAt), ["places"] = Time(placesAt) },
            ["rebuilding"] = activity.Rebuilding,
            ["rescanning"] = activity.Rescanning,
            ["refreshing"] = activity.Refreshing,
            ["logsNote"] = Note(activity.LogsNote),
            ["namesNote"] = Note(activity.NamesNote),
            ["savedRequest"] = activity.SavedRequest,
            // The wipe date the reset calls for, as the date field takes it: what "Set to last patch reset" puts there.
            ["lastReset"] = activity.LastReset is { } reset
                ? TrackerOptions.WipeDateFor(reset).ToString(DateFormat, CultureInfo.InvariantCulture)
                : null,
            ["findingReset"] = activity.FindingReset,
            ["resetSearchFailed"] = activity.ResetSearchFailed,
        };
        return new JsonObject { ["type"] = Type, ["data"] = data }.ToJsonString();
    }

    public static string FolderPicked(string path) =>
        new JsonObject { ["type"] = FolderPickedType, ["path"] = path }.ToJsonString();

    private static JsonNode? Time(DateTimeOffset? at) =>
        at is { } t ? JsonValue.Create(t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)) : null;

    private static JsonObject? Note((string Text, bool Error)? note) =>
        note is { } n ? new JsonObject { ["text"] = n.Text, ["error"] = n.Error } : null;
}
