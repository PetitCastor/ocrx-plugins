using ItemTrackerPlugin.App;
using Ocrx.Sdk;

namespace ItemTrackerPlugin.Tests;

public sealed class ItemTrackerSettingsTests
{
    [Theory]
    [InlineData("", true, null)]
    [InlineData("   ", true, null)]
    [InlineData("2026-10-10", true, "2026-10-10")]
    [InlineData(" 2026-10-10 ", true, "2026-10-10")]
    [InlineData("10/10/2026", false, null)]
    [InlineData("2026-13-01", false, null)]
    [InlineData("yesterday", false, null)]
    public void Wipe_date_is_blank_or_iso(string value, bool accepted, string? expected)
    {
        Assert.Equal(accepted, ItemTracker.TryParseWipeDate(value, out var date));
        Assert.Equal(expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), date);
    }
}
