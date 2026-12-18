namespace SignaturePlugin;

/// <summary>
/// The settings in effect, in canonical form, swapped whole once an apply has saved them. The page's
/// form is read from this, from any thread, so it never shows half of one apply and half of the next.
/// </summary>
internal sealed record SettingsValues(
    string Shape, string Font, string Color, int Opacity, string Position, int Scale, int RoiScale)
{
    public static SettingsValues From(SignaturePluginConfig config) => new(
        OverlayShapes.Normalize(config.OverlayShape),
        OverlayFonts.Normalize(config.OverlayFont),
        OverlayColors.Normalize(config.OverlayColor),
        OverlayOpacities.Normalize(config.OverlayOpacity),
        OverlayPositions.Normalize(config.Position),
        OverlayScales.Normalize(config.OverlayScale),
        RoiScales.Normalize(config.RoiScale));
}
