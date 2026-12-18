using Ocrx.Sdk;
using Xunit;

namespace SignaturePlugin.Tests;

public class OverlayShapesTests
{
    [Theory]
    [InlineData(OverlayShapes.Rounded, 6)]
    [InlineData(OverlayShapes.Square, 0)]
    public void AShape_SetsTheCornerRadius(string shape, int radius) =>
        Assert.Equal(radius, Apply(shape).CornerRadius);

    [Fact]
    public void Default_LeavesTheBaseRadius()
    {
        Assert.Equal(16, Apply(OverlayShapes.Default).CornerRadius);
        Assert.Equal(9, Apply(OverlayShapes.Default, new OverlaySpec { CornerRadius = 9 }).CornerRadius);
    }

    [Fact]
    public void UnknownShape_ExplainsTheSupportedValues()
    {
        var error = Assert.Throws<ArgumentException>(() => Apply("oval"));

        Assert.Contains("Unsupported overlayShape 'oval'", error.Message);
        Assert.Contains("default, rounded, square", error.Message);
    }

    private static OverlaySpec Apply(string shape, OverlaySpec? overlay = null)
    {
        overlay ??= new OverlaySpec();
        OverlayShapes.Apply(OverlayStyleTestConfig.With(overlay, config => config.OverlayShape = shape));
        return overlay;
    }
}
