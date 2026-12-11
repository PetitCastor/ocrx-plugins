using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.Window;

namespace ItemTrackerPlugin.Tests;

public sealed class SettingsMessageTests
{
    [Fact]
    public void The_settings_tab_gets_the_values_in_effect_and_what_is_running()
    {
        var options = new TrackerOptions
        {
            LogDir = @"E:\SC\LIVE",
            InceptionDate = new DateTimeOffset(2026, 10, 10, 0, 0, 0, TimeSpan.Zero),
            OpenAtStartup = false,
            Theme = WindowTheme.Dark,
        };
        var activity = new SettingsActivity(Refreshing: true, LogsNote: ("Saved.", false), NamesNote: ("offline", true));

        var message = JsonNode.Parse(SettingsMessage.From(
            options, @"C:\SC\LIVE", new DateTimeOffset(2026, 12, 1, 8, 30, 15, TimeSpan.FromHours(-5)), null, activity))!;

        Assert.Equal("ocrx:view-settings", message["type"]!.GetValue<string>());
        var data = message["data"]!;
        Assert.Equal(@"E:\SC\LIVE", data["logDir"]!.GetValue<string>());
        Assert.Equal(@"C:\SC\LIVE", data["defaultLogDir"]!.GetValue<string>());
        Assert.Equal("2026-10-10", data["inceptionDate"]!.GetValue<string>());
        Assert.False(data["openAtStartup"]!.GetValue<bool>());
        Assert.Equal("dark", data["theme"]!.GetValue<string>());
        Assert.Equal(["system", "light", "dark"], data["themes"]!.AsArray().Select(t => t!["value"]!.GetValue<string>()));
        Assert.Equal("2026-12-01T13:30:15Z", data["wiki"]!["items"]!.GetValue<string>());
        Assert.Null(data["wiki"]!["places"]);
        Assert.False(data["rebuilding"]!.GetValue<bool>());
        Assert.True(data["refreshing"]!.GetValue<bool>());
        Assert.Equal("Saved.", data["logsNote"]!["text"]!.GetValue<string>());
        Assert.False(data["logsNote"]!["error"]!.GetValue<bool>());
        Assert.True(data["namesNote"]!["error"]!.GetValue<bool>());
    }

    [Fact]
    public void No_inception_date_is_sent_blank()
    {
        var data = JsonNode.Parse(SettingsMessage.From(new TrackerOptions { LogDir = "x" }, "x", null, null, SettingsActivity.Idle))!["data"]!;

        Assert.Equal("", data["inceptionDate"]!.GetValue<string>());
        Assert.Null(data["logsNote"]);
    }

    [Fact]
    public void The_last_reset_is_sent_as_its_utc_day_and_none_as_null()
    {
        var evening = new SettingsActivity(FindingReset: true, LastReset: new DateTimeOffset(2026, 11, 13, 21, 30, 0, TimeSpan.FromHours(-5)));
        var data = JsonNode.Parse(SettingsMessage.From(new TrackerOptions { LogDir = "x" }, "x", null, null, evening))!["data"]!;

        // The wipe date a reset calls for is its UTC day (TrackerOptions.WipeDateFor), as a followed reset sets it.
        Assert.Equal("2026-11-14", data["lastReset"]!.GetValue<string>());
        Assert.True(data["findingReset"]!.GetValue<bool>());
        Assert.False(data["resetSearchFailed"]!.GetValue<bool>());

        var none = JsonNode.Parse(SettingsMessage.From(new TrackerOptions { LogDir = "x" }, "x", null, null, SettingsActivity.Idle))!["data"]!;
        Assert.Null(none["lastReset"]);
        Assert.False(none["findingReset"]!.GetValue<bool>());
    }

    /// <summary>
    /// The page matches these strings, and these field names; a rename on one side only would leave the tab
    /// waiting forever or its buttons asking for nothing.
    /// </summary>
    [Fact]
    public void The_page_reads_and_sends_the_same_types_and_fields()
    {
        var view = Path.Combine(AppContext.BaseDirectory, "view");
        var main = File.ReadAllText(Path.Combine(view, "main.js"));
        var settings = File.ReadAllText(Path.Combine(view, "settings.js"));

        Assert.Contains($"\"{SettingsMessage.Type}\"", main, StringComparison.Ordinal);
        Assert.Contains($"\"{SettingsMessage.FolderPickedType}\"", main, StringComparison.Ordinal);
        Assert.Contains($"\"{ViewCommand.Type}\"", settings, StringComparison.Ordinal);
        Assert.Contains("postMessage(message)", main, StringComparison.Ordinal);
        foreach (var command in new[] { "saveLogSource", "setOpenAtStartup", "setTheme", "refreshWiki", "rescanLogs", "browseLogDir" })
            Assert.Contains($"\"{command}\"", main, StringComparison.Ordinal);

        var data = JsonNode.Parse(SettingsMessage.From(new TrackerOptions { LogDir = "x" }, "x", null, null, SettingsActivity.Idle))!["data"]!;
        foreach (var key in data.AsObject().Select(p => p.Key))
            Assert.True(main.Contains($"{key}", StringComparison.Ordinal) || settings.Contains($".{key}", StringComparison.Ordinal), key);
    }
}
