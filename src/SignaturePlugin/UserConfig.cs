using System.Text.Json.Serialization;
using Ocrx.Sdk;

namespace SignaturePlugin;

internal sealed class SignaturePluginConfig : PluginConfig
{
    /// <summary>
    /// Retired: the theme that bundled shape, font and colours before each became its own setting.
    /// Read only so <see cref="OverlayThemeMigration"/> can carry it over, then cleared, and never
    /// written back.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OverlayTheme { get; set; }

    /// <summary>The overlay's corners; see <see cref="OverlayShapes"/>.</summary>
    public string OverlayShape { get; set; } = OverlayShapes.Default;

    /// <summary>The overlay's typeface; see <see cref="OverlayFonts"/>.</summary>
    public string OverlayFont { get; set; } = OverlayFonts.Default;

    /// <summary>The overlay's colour set; see <see cref="OverlayColors"/>.</summary>
    public string OverlayColor { get; set; } = OverlayColors.Default;

    /// <summary>The background's opacity as a percentage, 0 to 100; see <see cref="OverlayOpacities"/>.</summary>
    public int OverlayOpacity { get; set; } = OverlayOpacities.Default;

    public string Position { get; set; } = OverlayPositions.TopCenter;

    /// <summary>The overlay's size as a percentage of its full size, 50 to 100; see <see cref="OverlayScales"/>.</summary>
    public int OverlayScale { get; set; } = OverlayScales.Default;

    /// <summary>How much larger than calibrated the counter ROI is, as a percentage, 100 to 200; see <see cref="RoiScales"/>.</summary>
    public int RoiScale { get; set; } = RoiScales.Default;

    /// <summary>Whether the last load carried a retired <see cref="OverlayTheme"/> over, so the file
    /// still holds it; Program.cs then saves once. Not public, so never serialised.</summary>
    internal bool ThemeMigrated { get; private set; }

    protected override void AfterLoad(string configPath) => ThemeMigrated = OverlayThemeMigration.Apply(this);
}

internal static class UserConfig
{
    private const string ResourceName = "SignaturePlugin.config.json";

    public static string Ensure() =>
        ConfigSeed.EnsureInLocalAppData(typeof(UserConfig).Assembly, ResourceName, "SignaturePlugin");
}
