namespace SignaturePlugin;

/// <summary>
/// The raw values of one settings edit, as text, whichever surface it came from: the engine's Settings
/// panel (strings) or the page's form (a select's string, a slider's whole number written out). Null
/// means the setting was not edited.
/// </summary>
internal sealed record SettingsEdits(string? Theme, string? Position, string? Scale, string? RoiScale)
{
    public static SettingsEdits None { get; } = new(null, null, null, null);

    public bool IsEmpty => Theme is null && Position is null && Scale is null && RoiScale is null;
}
