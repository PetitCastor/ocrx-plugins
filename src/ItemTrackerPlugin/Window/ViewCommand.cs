using System.Text.Json;

namespace ItemTrackerPlugin.Window;

/// <summary>
/// A request from the window's Settings tab, posted by <c>view/settings.js</c> as
/// <c>{ "type": "ocrx:command", "command": ..., ... }</c>. The page is the plugin's own and loads
/// nothing from elsewhere, but its message is still read field by field: anything malformed is
/// dropped rather than half applied.
/// </summary>
/// <param name="LogDir">For <see cref="ViewCommandKind.SaveLogSource"/>, the folder typed or picked
/// (blank finds it automatically); for <see cref="ViewCommandKind.BrowseLogDir"/>, where the picker opens.</param>
/// <param name="InceptionDate">For <see cref="ViewCommandKind.SaveLogSource"/>: yyyy-MM-dd, or blank.</param>
/// <param name="Open">For <see cref="ViewCommandKind.SetOpenAtStartup"/>.</param>
/// <param name="Theme">For <see cref="ViewCommandKind.SetTheme"/>: a <see cref="WindowThemes"/> value.</param>
/// <param name="Request">For <see cref="ViewCommandKind.SaveLogSource"/>: the page's number for this save,
/// handed back when it ends; optional.</param>
internal sealed record ViewCommand(
    ViewCommandKind Kind,
    string? LogDir = null,
    string? InceptionDate = null,
    bool Open = false,
    string? Theme = null,
    int? Request = null)
{
    internal const string Type = "ocrx:command";

    /// <summary>Longer than any Windows path; a longer string is not a folder anyone typed.</summary>
    private const int MaxText = 32_767;

    public static bool TryParse(string json, out ViewCommand? command)
    {
        command = null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "type") != Type
                || Text(root, "command") is not { } name)
                return false;

            command = name switch
            {
                "saveLogSource" when Text(root, "logDir") is { } dir && Text(root, "inceptionDate") is { } date
                    => new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: dir, InceptionDate: date, Request: Number(root, "request")),
                "setOpenAtStartup" when Flag(root, "value") is { } open
                    => new ViewCommand(ViewCommandKind.SetOpenAtStartup, Open: open),
                "setTheme" when Text(root, "value") is { } theme
                    => new ViewCommand(ViewCommandKind.SetTheme, Theme: theme),
                "refreshWiki" => new ViewCommand(ViewCommandKind.RefreshWiki),
                "rescanLogs" => new ViewCommand(ViewCommandKind.RescanLogs),
                "browseLogDir" => new ViewCommand(ViewCommandKind.BrowseLogDir, LogDir: Text(root, "logDir") ?? ""),
                _ => null,
            };
            return command is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: <= MaxText } text
            ? text
            : null;

    private static int? Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static bool? Flag(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}
