using Ocrx.Sdk;
using Xunit;

namespace SignaturePlugin.Tests;

public class OverlayColorsTests
{
    [Fact]
    public void Default_LeavesTheBaseColours()
    {
        var overlay = Apply(OverlayColors.Default, new OverlaySpec { ForegroundColor = "#010203", BackgroundColor = "#040506" });

        Assert.Equal(("#010203", "#040506", null, 0),
            (overlay.ForegroundColor, overlay.BackgroundColor, overlay.BorderColor, overlay.BorderWidth));
    }

    [Fact]
    public void Citizen_PaintsTheCyanSet()
    {
        var overlay = Apply(OverlayColors.Citizen);

        Assert.Equal(("#B8F2FF", "#071D2B", "#32BDE6", 2),
            (overlay.ForegroundColor, overlay.BackgroundColor, overlay.BorderColor, overlay.BorderWidth));
    }

    [Fact]
    public void Retro_PaintsTheYellowOnPurpleSet()
    {
        var overlay = Apply(OverlayColors.Retro);

        Assert.Equal(("#FFEF5A", "#1A1435", "#6B5BA8", 1),
            (overlay.ForegroundColor, overlay.BackgroundColor, overlay.BorderColor, overlay.BorderWidth));
    }

    [Fact]
    public void AColourSet_LeavesTheShapeAndFontAlone()
    {
        var overlay = Apply(OverlayColors.Retro);

        Assert.Equal((16, "Segoe UI", 0), (overlay.CornerRadius, overlay.FontFamily, overlay.CornerAccentLength));
    }

    [Fact]
    public void UnknownColour_FallsBackToDefault()
    {
        var overlay = Apply("neon", new OverlaySpec { ForegroundColor = "#010203" });

        Assert.Equal(("#010203", null), (overlay.ForegroundColor, overlay.BorderColor));
        Assert.Equal(OverlayColors.Default, OverlayColors.Resolve("neon"));
    }

    private static OverlaySpec Apply(string color, OverlaySpec? overlay = null)
    {
        overlay ??= new OverlaySpec();
        OverlayColors.Apply(OverlayStyleTestConfig.With(overlay, config => config.OverlayColor = color));
        return overlay;
    }
}
