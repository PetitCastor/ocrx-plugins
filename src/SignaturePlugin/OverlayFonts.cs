using Ocrx.Sdk;

namespace SignaturePlugin;

/// <summary>Applies the user's chosen typeface to the optional overlay sink.</summary>
/// <remarks>
/// A font carries its own size and box: Press Start 2P at 24 pt is far wider than Segoe UI at the
/// same size, so the box has to grow with it or the longest reading is cut off. The widths are the
/// ones the retired themes shipped with, measured against the longest reading the table can produce
/// (the Savrilium/Aslarite tie).
/// </remarks>
internal static class OverlayFonts
{
    public const string Default = "default";
    public const string Rajdhani = "rajdhani";
    public const string PressStart = "pressstart2p";

    private const int SdkDefaultWidth = 560;
    private const int SdkDefaultHeight = 88;

    /// <summary>
    /// The selectable fonts and their display labels — the single source the settings spec is
    /// generated from, so the projected option list can never drift from what <see cref="Apply"/>
    /// understands.
    /// </summary>
    public static readonly IReadOnlyList<SettingsOption> Options =
    [
        new SettingsOption(Default, "Default (Segoe UI)"),
        new SettingsOption(Rajdhani, "Rajdhani"),
        new SettingsOption(PressStart, "Press Start 2P"),
    ];

    /// <summary>The font value in canonical form: trimmed and lower-cased, a null/blank reading as
    /// <see cref="Default"/>.</summary>
    public static string Normalize(string? font) =>
        string.IsNullOrWhiteSpace(font) ? Default : font.Trim().ToLowerInvariant();

    /// <summary>Whether <paramref name="font"/> (already normalized) is one this plugin can apply.</summary>
    public static bool IsKnown(string font) =>
        Options.Any(option => string.Equals(option.Value, font, StringComparison.Ordinal));

    public static void Apply(SignaturePluginConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var font = Normalize(config.OverlayFont);
        if (!IsKnown(font))
            throw new ArgumentException(
                $"Unsupported overlayFont '{config.OverlayFont}'. Use one of: {string.Join(", ", Options.Select(option => option.Value))}.",
                nameof(config.OverlayFont));

        if (OverlayOutput.Find(config) is not { } overlay) return;

        switch (font)
        {
            case Default:
                // Segoe UI is the SDK's own font; its family and size stay whatever the base carries.
                Box(overlay, width: 420, height: SdkDefaultHeight);
                break;
            case Rajdhani:
                overlay.FontFamily = "Rajdhani SemiBold";
                overlay.FontFile = FontPath("Rajdhani-SemiBold.ttf");
                overlay.FontSize = 28;
                overlay.UsePixelText = false;
                Box(overlay, width: 450, height: 76);
                break;
            case PressStart:
                overlay.FontFamily = "Press Start 2P";
                overlay.FontFile = FontPath("PressStart2P-Regular.ttf");
                overlay.FontSize = 24;
                overlay.UsePixelText = true;
                Box(overlay, width: 560, height: SdkDefaultHeight);
                break;
        }
    }

    /// <summary>
    /// Sizes the box for the font, but only a dimension still at the SDK default that every saved
    /// config carries — a width or height the user set by hand in config.json is theirs and stays.
    /// </summary>
    private static void Box(OverlaySpec overlay, int width, int height)
    {
        if (overlay.Width == SdkDefaultWidth)
            overlay.Width = width;
        if (overlay.Height == SdkDefaultHeight)
            overlay.Height = height;
    }

    private static string FontPath(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", fileName);
        if (!File.Exists(path))
            throw new InvalidOperationException($"The selected overlay font requires packaged font '{fileName}', but it was not found at '{path}'.");
        return path;
    }
}
