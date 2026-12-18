using Ocrx.Sdk;
using Xunit;

namespace SignaturePlugin.Tests;

public class OverlayPositionsTests
{
    [Theory]
    [InlineData("topleft", OverlayAnchor.TopLeft)]
    [InlineData("topcenter", OverlayAnchor.TopCenter)]
    [InlineData("topright", OverlayAnchor.TopRight)]
    [InlineData("middleleft", OverlayAnchor.MiddleLeft)]
    [InlineData("center", OverlayAnchor.Center)]
    [InlineData("middleright", OverlayAnchor.MiddleRight)]
    [InlineData("bottomleft", OverlayAnchor.BottomLeft)]
    [InlineData("bottomcenter", OverlayAnchor.BottomCenter)]
    [InlineData("bottomright", OverlayAnchor.BottomRight)]
    public void KnownPosition_SetsTheMatchingAnchor(string position, OverlayAnchor anchor)
    {
        var overlay = Apply(position);

        Assert.Equal(anchor, overlay.Anchor);
    }

    [Fact]
    public void BlankPosition_DefaultsToTopCenter()
    {
        var overlay = Apply("");

        Assert.Equal(OverlayAnchor.TopCenter, overlay.Anchor);
    }

    /// <summary>A position hand-typed into config.json that this version does not know falls back to
    /// Top Center instead of stopping the plugin at startup.</summary>
    [Fact]
    public void UnknownPosition_FallsBackToTopCenter()
    {
        Assert.Equal(OverlayAnchor.TopCenter, Apply("offscreen").Anchor);
        Assert.Equal(OverlayPositions.TopCenter, OverlayPositions.Resolve("offscreen"));
        Assert.False(OverlayPositions.IsKnown(OverlayPositions.Normalize("offscreen")));
    }

    private static OverlaySpec Apply(string position)
    {
        var overlay = new OverlaySpec();
        var config = new SignaturePluginConfig
        {
            Position = position,
            Outputs = [new SinkSpec { Type = "overlay", Overlay = overlay }],
        };

        OverlayPositions.Apply(config);
        return overlay;
    }
}
