using System.Text.Json;

namespace ItemTrackerPlugin.Page;

/// <summary>
/// A request from the page's Settings tab, posted by <c>view/settings.js</c> as
/// <c>{ "type": "ocrx:command", "command": ..., ... }</c>. The page is the plugin's own and loads
/// nothing from elsewhere, but its message is still read field by field: anything malformed is
/// dropped rather than half applied.
/// </summary>
/// <param name="LogDir">For <see cref="ViewCommandKind.SaveLogSource"/>, the folder typed or picked
/// (blank finds it automatically); for <see cref="ViewCommandKind.BrowseLogDir"/>, where the picker opens.</param>
/// <param name="InceptionDate">For <see cref="ViewCommandKind.SaveLogSource"/>: yyyy-MM-dd, or blank.</param>
/// <param name="Place">For <see cref="ViewCommandKind.Remember"/>: the place picked, null for none.</param>
/// <param name="ResetSeen">For <see cref="ViewCommandKind.Remember"/>: when the reset whose notice was closed
/// happened, null for none.</param>
/// <param name="Request">For <see cref="ViewCommandKind.SaveLogSource"/>: the page's number for this save,
/// handed back when it ends; optional.</param>
internal sealed record ViewCommand(
    ViewCommandKind Kind,
    string? LogDir = null,
    string? InceptionDate = null,
    int? Request = null,
    string? Place = null,
    string? ResetSeen = null)
{
    internal const string Type = "ocrx:command";

    /// <summary>Longer than any Windows path; a longer string is not a folder anyone typed.</summary>
    private const int MaxText = 32_767;

    /// <summary>A location id or a timestamp is far shorter; a longer one is not the page's.</summary>
    private const int MaxMemoryText = 256;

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
                "refreshWiki" => new ViewCommand(ViewCommandKind.RefreshWiki),
                "rescanLogs" => new ViewCommand(ViewCommandKind.RescanLogs),
                "browseLogDir" => new ViewCommand(ViewCommandKind.BrowseLogDir, LogDir: Text(root, "logDir") ?? ""),
                "remember" when Memory(root, "place", out var place) && Memory(root, "resetSeen", out var resetSeen)
                    => new ViewCommand(ViewCommandKind.Remember, Place: place, ResetSeen: resetSeen),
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

    /// <summary>
    /// A string up to <see cref="MaxMemoryText"/>, or null for none. The page always sends both fields, so
    /// an absent one, like anything else, refuses the request: a bare <c>remember</c> must not wipe the memory.
    /// </summary>
    private static bool Memory(JsonElement root, string name, out string? text)
    {
        text = null;
        if (!root.TryGetProperty(name, out var value)) return false;
        if (value.ValueKind == JsonValueKind.Null) return true;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: <= MaxMemoryText } s) return false;
        text = s;
        return true;
    }

    private static int? Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;
}
