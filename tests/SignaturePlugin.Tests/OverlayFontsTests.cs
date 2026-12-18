using Ocrx.Sdk;
using Xunit;

namespace SignaturePlugin.Tests;

public class OverlayFontsTests
{
    [Fact]
    public void Default_KeepsTheBaseFontAndNarrowsTheUntouchedSdkWidth()
    {
        var overlay = Apply(OverlayFonts.Default);

        Assert.Equal("Segoe UI", overlay.FontFamily);
        Assert.Null(overlay.FontFile);
        Assert.Equal(24, overlay.FontSize);
        Assert.Equal(420, overlay.Width);
        Assert.Equal(88, overlay.Height);
    }

    [Fact]
    public void Default_LeavesAHandSetFontAndBoxUntouched()
    {
        var overlay = Apply(OverlayFonts.Default, new OverlaySpec { FontFamily = "Custom Font", Width = 321, Height = 65 });

        Assert.Equal(("Custom Font", 321, 65), (overlay.FontFamily, overlay.Width, overlay.Height));
    }

    [Fact]
    public void Rajdhani_SetsThePackagedFontAndItsBox()
    {
        var overlay = Apply(OverlayFonts.Rajdhani);

        Assert.Equal("Rajdhani SemiBold", overlay.FontFamily);
        Assert.EndsWith(Path.Combine("Assets", "Fonts", "Rajdhani-SemiBold.ttf"), overlay.FontFile);
        Assert.Equal(28, overlay.FontSize);
        Assert.False(overlay.UsePixelText);
        Assert.Equal((450, 76), (overlay.Width, overlay.Height));
    }

    [Fact]
    public void PressStart_SetsThePixelFontAndItsWiderBox()
    {
        var overlay = Apply(OverlayFonts.PressStart);

        Assert.Equal("Press Start 2P", overlay.FontFamily);
        Assert.EndsWith(Path.Combine("Assets", "Fonts", "PressStart2P-Regular.ttf"), overlay.FontFile);
        Assert.Equal(24, overlay.FontSize);
        Assert.True(overlay.UsePixelText);
        Assert.Equal((560, 88), (overlay.Width, overlay.Height));
    }

    [Fact]
    public void AFont_KeepsAWidthAndHeightTheUserSetByHand()
    {
        var overlay = Apply(OverlayFonts.Rajdhani, new OverlaySpec { Width = 500, Height = 90 });

        Assert.Equal((500, 90), (overlay.Width, overlay.Height));
        Assert.Equal(28, overlay.FontSize);
    }

    [Fact]
    public void UnknownFont_ExplainsTheSupportedValues()
    {
        var error = Assert.Throws<ArgumentException>(() => Apply("comic"));

        Assert.Contains("Unsupported overlayFont 'comic'", error.Message);
        Assert.Contains("default, rajdhani, pressstart2p", error.Message);
    }

    private static OverlaySpec Apply(string font, OverlaySpec? overlay = null)
    {
        overlay ??= new OverlaySpec();
        OverlayFonts.Apply(OverlayStyleTestConfig.With(overlay, config => config.OverlayFont = font));
        return overlay;
    }
}
