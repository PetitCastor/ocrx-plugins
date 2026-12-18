namespace SignaturePlugin;

/// <summary>
/// Turns the retired <c>overlayTheme</c> setting into the separate shape, font, colour and opacity
/// settings that replaced it, so a user who picked a theme keeps its look after the update.
/// </summary>
/// <remarks>
/// Runs on every load (<see cref="SignaturePluginConfig"/>'s <c>AfterLoad</c>) and clears the theme,
/// so it is idempotent. Program.cs saves the file once when a theme was found, so the key leaves
/// config.json at the first start after the update: otherwise every restart until the next settings
/// save would map it again, over any value the user had since written by hand. The config seeder adds the new
/// keys at their defaults to an older file before this runs, which is why a known theme overrides
/// them rather than filling only missing ones. Two differences from the old Star Citizen theme are
/// accepted: its 4 px corners become the 6 px Rounded shape, and its corner accents are gone.
/// </remarks>
internal static class OverlayThemeMigration
{
    /// <returns>True when the config named a theme, whatever it was: the file still holds the key and
    /// should be saved without it.</returns>
    public static bool Apply(SignaturePluginConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (config.OverlayTheme is not { } saved) return false;
        var theme = saved.Trim().ToLowerInvariant();
        config.OverlayTheme = null;

        switch (theme)
        {
            case "citizen":
                config.OverlayShape = OverlayShapes.Rounded;
                config.OverlayFont = OverlayFonts.Rajdhani;
                config.OverlayColor = OverlayColors.Citizen;
                config.OverlayOpacity = 92; // the theme's background alpha of 235
                break;
            case "retro":
                config.OverlayShape = OverlayShapes.Square;
                config.OverlayFont = OverlayFonts.PressStart;
                config.OverlayColor = OverlayColors.Retro;
                config.OverlayOpacity = 94; // the theme's background alpha of 240
                break;
            // "default", absent, or a value no version ever shipped: the defaults already describe it.
            // An unknown theme used to stop the plugin at startup; dropping it is kinder.
        }
        return true;
    }
}
