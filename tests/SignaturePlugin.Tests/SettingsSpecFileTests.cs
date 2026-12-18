using System.Text.Json;
using Ocrx.Sdk;
using Xunit;

namespace SignaturePlugin.Tests;

public class SettingsSpecFileTests
{
    [Fact]
    public void ShippedSpec_ShapeOptions_MatchTheLiveOptions() =>
        AssertOptionsMatch("overlayShape", OverlayShapes.Options);

    [Fact]
    public void ShippedSpec_FontOptions_MatchTheLiveOptions() =>
        AssertOptionsMatch("overlayFont", OverlayFonts.Options);

    [Fact]
    public void ShippedSpec_ColorOptions_MatchTheLiveOptions() =>
        AssertOptionsMatch("overlayColor", OverlayColors.Options);

    [Fact]
    public void ShippedSpec_Opacity_MatchesTheLiveField()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "settings-spec.json")));
        var shipped = doc.RootElement.GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("id").GetString() == "overlayOpacity");

        Assert.Equal((int)SettingsFieldType.Int, shipped.GetProperty("type").GetInt32());
        Assert.Equal("Opacity (%)", shipped.GetProperty("label").GetString());
        Assert.Equal(OverlayOpacities.Min, shipped.GetProperty("min").GetDouble());
        Assert.Equal(OverlayOpacities.Max, shipped.GetProperty("max").GetDouble());
        Assert.Equal(OverlayOpacities.Default.ToString(), shipped.GetProperty("value").GetString());
    }

    [Fact]
    public void ShippedSpec_ListsTheFieldsInTheLiveOrder()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "settings-spec.json")));

        Assert.Equal(
            ["overlayShape", "overlayFont", "overlayColor", "overlayScale", "overlayOpacity", "position", "roiScale"],
            doc.RootElement.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("id").GetString()));
    }

    [Fact]
    public void ShippedSpec_PositionOptions_MatchTheLiveOptions() =>
        AssertOptionsMatch("position", OverlayPositions.Options);

    [Fact]
    public void ShippedSpec_Scale_MatchesTheLiveField()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "settings-spec.json")));
        var shipped = doc.RootElement.GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("id").GetString() == "overlayScale");

        Assert.Equal((int)SettingsFieldType.Int, shipped.GetProperty("type").GetInt32());
        Assert.Equal("Size (%)", shipped.GetProperty("label").GetString());
        Assert.Equal(OverlayScales.Min, shipped.GetProperty("min").GetDouble());
        Assert.Equal(OverlayScales.Max, shipped.GetProperty("max").GetDouble());
        Assert.Equal(OverlayScales.Default.ToString(), shipped.GetProperty("value").GetString());
    }

    [Fact]
    public void ShippedSpec_RoiScale_MatchesTheLiveField()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "settings-spec.json")));
        var shipped = doc.RootElement.GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("id").GetString() == "roiScale");

        Assert.Equal((int)SettingsFieldType.Int, shipped.GetProperty("type").GetInt32());
        Assert.Equal("Scan area (%)", shipped.GetProperty("label").GetString());
        Assert.Equal("Detection", shipped.GetProperty("group").GetString());
        Assert.Equal(RoiScales.Min, shipped.GetProperty("min").GetDouble());
        Assert.Equal(RoiScales.Max, shipped.GetProperty("max").GetDouble());
        Assert.Equal(RoiScales.Default.ToString(), shipped.GetProperty("value").GetString());
    }

    // settings-spec.json is what the engine shows before the plugin connects; once connected it shows
    // the live spec built from the same Options lists. A label that differs between the two flips in
    // the UI the moment the plugin starts.
    private static void AssertOptionsMatch(string fieldId, IReadOnlyList<SettingsOption> live)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "settings-spec.json")));
        var field = doc.RootElement.GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("id").GetString() == fieldId);
        var shipped = field.GetProperty("options").EnumerateArray()
            .Select(o => (o.GetProperty("value").GetString()!, o.GetProperty("label").GetString()!))
            .ToList();

        Assert.Equal(live.Select(o => (o.Value, o.Label)).ToList(), shipped);
    }
}
