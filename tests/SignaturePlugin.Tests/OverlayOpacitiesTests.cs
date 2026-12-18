using Ocrx.Sdk;
using Xunit;

namespace SignaturePlugin.Tests;

public class OverlayOpacitiesTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(50, 128)]
    [InlineData(88, 224)] // the SDK's own default alpha, so the default setting changes nothing
    [InlineData(92, 235)]
    [InlineData(94, 240)]
    [InlineData(100, 255)]
    public void APercentage_SetsTheBackgroundAlpha(int percent, int alpha)
    {
        var overlay = new OverlaySpec();

        OverlayOpacities.Apply(OverlayStyleTestConfig.With(overlay, config => config.OverlayOpacity = percent));

        Assert.Equal(alpha, overlay.BackgroundAlpha);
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
