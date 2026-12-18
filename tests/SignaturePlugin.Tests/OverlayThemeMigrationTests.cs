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
