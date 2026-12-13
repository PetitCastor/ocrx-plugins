namespace SignaturePlugin;

/// <summary>
/// The four settings in effect, in canonical form, swapped whole once an apply has saved them. The page's
/// form is read from this, from any thread, so it never shows half of one apply and half of the next.
/// </summary>
internal sealed record SettingsValues(string Theme, string Position, int Scale, int RoiScale)
{
    public static SettingsValues From(SignaturePluginConfig config) => new(
        OverlayThemes.Normalize(config.OverlayTheme),
        OverlayPositions.Normalize(config.Position),
        OverlayScales.Normalize(config.OverlayScale),
        RoiScales.Normalize(config.RoiScale));
}
