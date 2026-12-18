using Ocrx.Sdk;
using Xunit;

namespace SignaturePlugin.Tests;

/// <summary>
/// A config saved before shape, font, colour and opacity were separate settings names a theme instead;
/// its user must see the same overlay after the update.
/// </summary>
public class OverlayThemeMigrationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sig-theme").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Citizen_BecomesRoundedRajdhaniInItsColours()
    {
        var config = Load("citizen");

        Assert.Equal((OverlayShapes.Rounded, OverlayFonts.Rajdhani, OverlayColors.Citizen, 92),
            (config.OverlayShape, config.OverlayFont, config.OverlayColor, config.OverlayOpacity));
        Assert.Null(config.OverlayTheme);
        Assert.True(config.ThemeMigrated);
    }

    [Fact]
    public void Retro_BecomesSquarePressStartInItsColours()
    {
        var config = Load("Retro ");

        Assert.Equal((OverlayShapes.Square, OverlayFonts.PressStart, OverlayColors.Retro, 94),
            (config.OverlayShape, config.OverlayFont, config.OverlayColor, config.OverlayOpacity));
    }

    [Theory]
    [InlineData("default")]
    [InlineData("neon")] // never shipped: it used to stop the plugin at startup, now it is dropped
    public void DefaultOrUnknown_KeepsTheDefaults(string theme)
    {
        var config = Load(theme);

        Assert.Equal((OverlayShapes.Default, OverlayFonts.Default, OverlayColors.Default, OverlayOpacities.Default),
            (config.OverlayShape, config.OverlayFont, config.OverlayColor, config.OverlayOpacity));
        Assert.Null(config.OverlayTheme);
    }

    /// <summary>
    /// The seeder adds the new keys at their defaults before the plugin first loads the file, so the
    /// theme has to win over them.
    /// </summary>
    [Fact]
    public void ATheme_OverridesTheDefaultsTheSeederAdded()
    {
        var config = Load("citizen", """
            "overlayShape": "default",
            "overlayFont": "default",
            "overlayColor": "default",
            "overlayOpacity": 88,
            """);

        Assert.Equal((OverlayFonts.Rajdhani, 92), (config.OverlayFont, config.OverlayOpacity));
    }

    [Fact]
    public void AConfigWithNoTheme_IsNotFlaggedForASave()
    {
        var path = Path.Combine(_dir, "plain.json");
        File.WriteAllText(path, """{ "overlayFont": "rajdhani", "outputs": [] }""");

        Assert.False(PluginConfig.Load<SignaturePluginConfig>(path).ThemeMigrated);
    }

    /// <summary>
    /// Every live settings edit styles a clone, and the clone runs the load hook again. It must see the
    /// carried-over values, not re-map a theme or fall back to the defaults.
    /// </summary>
    [Fact]
    public void ACloneAfterTheMigration_KeepsTheCarriedOverValues()
    {
        var path = Write("retro");
        var config = PluginConfig.Load<SignaturePluginConfig>(path);
        config.OverlayShape = OverlayShapes.Rounded; // a later edit, after the theme was carried over

        var clone = config.CloneForSettings<SignaturePluginConfig>(path);

        Assert.Equal((OverlayShapes.Rounded, OverlayFonts.PressStart, OverlayColors.Retro, 94),
            (clone.OverlayShape, clone.OverlayFont, clone.OverlayColor, clone.OverlayOpacity));
        Assert.Null(clone.OverlayTheme);
        Assert.False(clone.ThemeMigrated);
    }

    [Fact]
    public void TheNextSave_DropsTheThemeFromTheFile()
    {
        var path = Write("citizen");
        var config = PluginConfig.Load<SignaturePluginConfig>(path);

        config.Save(path);

        var text = File.ReadAllText(path);
        Assert.DoesNotContain("overlayTheme", text);
        Assert.Equal(OverlayFonts.Rajdhani, PluginConfig.Load<SignaturePluginConfig>(path).OverlayFont);
    }

    private SignaturePluginConfig Load(string theme, string extra = "") =>
        PluginConfig.Load<SignaturePluginConfig>(Write(theme, extra));

    private string Write(string theme, string extra = "")
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(path, $$"""
            {
              {{extra}}
              "overlayTheme": "{{theme}}",
              "outputs": [ { "type": "overlay", "overlay": { "template": "{cluster}" } } ]
            }
            """);
        return path;
    }
}
