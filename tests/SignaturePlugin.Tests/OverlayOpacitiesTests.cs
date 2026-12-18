using Ocrx.Sdk;
using Xunit;

namespace SignaturePlugin.Tests;

public class OverlayOpacitiesTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 128)]
    [InlineData(92, 235)]
    [InlineData(94, 240)]
    [InlineData(100, 255)]
    public void APercentage_SetsTheBackgroundAlpha(int percent, int alpha)
    {
        var overlay = new OverlaySpec();

        OverlayOpacities.Apply(OverlayStyleTestConfig.With(overlay, config => config.OverlayOpacity = percent));

        Assert.Equal(alpha, overlay.BackgroundAlpha);
    }

    /// <summary>
    /// The default leaves the base alpha alone, so a <c>backgroundAlpha</c> written in config.json before
    /// this setting existed is not silently replaced; 88 % is the SDK's own 224 anyway.
    /// </summary>
    [Fact]
    public void Default_KeepsTheBaseAlpha()
    {
        var overlay = new OverlaySpec { BackgroundAlpha = 150 };

        OverlayOpacities.Apply(OverlayStyleTestConfig.With(overlay, config => config.OverlayOpacity = OverlayOpacities.Default));

        Assert.Equal(150, overlay.BackgroundAlpha);
        Assert.Equal(224, OverlayOpacities.ToAlpha(OverlayOpacities.Default));
    }

    [Theory]
    [InlineData(-20, 0)]
    [InlineData(150, 255)]
    public void AHandEditedValueOutOfRange_Clamps(int percent, int alpha) =>
        Assert.Equal(alpha, OverlayOpacities.ToAlpha(percent));

    [Theory]
    [InlineData("0", true)]
    [InlineData("100", true)]
    [InlineData("-1", false)]
    [InlineData("101", false)]
    [InlineData("50.5", false)]
    [InlineData("", false)]
    public void TryParse_AcceptsOnlyWholePercentagesInRange(string value, bool accepted) =>
        Assert.Equal(accepted, OverlayOpacities.TryParse(value, out _));
}
