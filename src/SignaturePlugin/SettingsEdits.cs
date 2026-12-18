namespace SignaturePlugin;

/// <summary>
/// The raw values of one settings edit, as text, whichever surface it came from: the engine's Settings
/// panel (strings) or the page's form (a select's string, a slider's whole number written out). Null
/// means the setting was not edited.
/// </summary>
internal sealed record SettingsEdits(
    string? Shape = null, string? Font = null, string? Color = null, string? Opacity = null,
    string? Position = null, string? Scale = null, string? RoiScale = null)
{
    public static SettingsEdits None { get; } = new();

    public bool IsEmpty =>
        Shape is null && Font is null && Color is null && Opacity is null
        && Position is null && Scale is null && RoiScale is null;
}
