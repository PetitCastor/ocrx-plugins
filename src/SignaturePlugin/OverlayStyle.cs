namespace SignaturePlugin;

/// <summary>Applies every overlay setting, in the one order that composes them correctly.</summary>
internal static class OverlayStyle
{
    /// <summary>
    /// Font first, because it sizes the box; then shape, colours and opacity, which only restyle it;
    /// then the size slider, which scales whatever the others produced; position last, which only
    /// anchors it. Startup and a live settings change both come through here, so they cannot apply
    /// the settings in different orders.
    /// </summary>
    public static void Apply(SignaturePluginConfig config)
    {
        OverlayFonts.Apply(config);
        OverlayShapes.Apply(config);
        OverlayColors.Apply(config);
        OverlayOpacities.Apply(config);
        OverlayScales.Apply(config);
        OverlayPositions.Apply(config);
    }
}
