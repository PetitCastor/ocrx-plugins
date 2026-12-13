using ItemTrackerPlugin.Page;

namespace ItemTrackerPlugin.Tests;

public sealed class ViewCommandTests
{
    [Fact]
    public void Each_request_of_the_settings_tab_is_read()
    {
        Assert.Equal(
            new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: @"E:\SC\LIVE", InceptionDate: "2026-10-10"),
            Parse("""{"type":"ocrx:command","command":"saveLogSource","logDir":"E:\\SC\\LIVE","inceptionDate":"2026-10-10"}"""));
        Assert.Equal(new ViewCommand(ViewCommandKind.RefreshWiki), Parse("""{"type":"ocrx:command","command":"refreshWiki"}"""));
        Assert.Equal(new ViewCommand(ViewCommandKind.RescanLogs), Parse("""{"type":"ocrx:command","command":"rescanLogs"}"""));
        Assert.Equal(
            new ViewCommand(ViewCommandKind.BrowseLogDir, LogDir: ""),
            Parse("""{"type":"ocrx:command","command":"browseLogDir"}"""));
        Assert.Equal(
            new ViewCommand(ViewCommandKind.Remember, Place: "3058615591", ResetSeen: "2026-10-25T18:30:00Z"),
            Parse("""{"type":"ocrx:command","command":"remember","place":"3058615591","resetSeen":"2026-10-25T18:30:00Z"}"""));
        Assert.Equal(
            new ViewCommand(ViewCommandKind.Remember),
            Parse("""{"type":"ocrx:command","command":"remember","place":null,"resetSeen":null}"""));
    }

    [Theory]
    [InlineData("123456789", 123456789)]
    [InlineData("\"5\"", null)]
    [InlineData("1.5", null)]
    [InlineData("99999999999", null)]
    public void A_save_number_is_read_when_it_is_a_whole_number(string request, int? expected)
    {
        var command = Parse($$"""{"type":"ocrx:command","command":"saveLogSource","logDir":"","inceptionDate":"","request":{{request}}}""");

        Assert.Equal(expected, command!.Request);
    }

    /// <summary>A blank log folder and a blank date are both meaningful: find it, read everything.</summary>
    [Fact]
    public void Blank_values_are_kept_for_the_plugin_to_decide()
    {
        Assert.Equal(
            new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "", InceptionDate: ""),
            Parse("""{"type":"ocrx:command","command":"saveLogSource","logDir":"","inceptionDate":""}"""));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("\"ocrx:command\"")]
    [InlineData("[]")]
    [InlineData("""{"command":"refreshWiki"}""")]
    [InlineData("""{"type":"ocrx:view-data","command":"refreshWiki"}""")]
    [InlineData("""{"type":"ocrx:command","command":"deleteEverything"}""")]
    [InlineData("""{"type":"ocrx:command","command":7}""")]
    [InlineData("""{"type":"ocrx:command","command":"saveLogSource","logDir":"E:\\SC"}""")]
    [InlineData("""{"type":"ocrx:command","command":"saveLogSource","logDir":3,"inceptionDate":""}""")]
    // Item Tracker 1.1's window settings are gone with its window.
    [InlineData("""{"type":"ocrx:command","command":"setOpenAtStartup","value":false}""")]
    [InlineData("""{"type":"ocrx:command","command":"setTheme","value":"dark"}""")]
    [InlineData("""{"type":"ocrx:command","command":"remember","place":7,"resetSeen":null}""")]
    [InlineData("""{"type":"ocrx:command","command":"remember","place":null,"resetSeen":false}""")]
    // A bare request must not wipe the memory: the page always sends both fields.
    [InlineData("""{"type":"ocrx:command","command":"remember"}""")]
    [InlineData("""{"type":"ocrx:command","command":"remember","place":"3058615591"}""")]
    public void Anything_else_is_dropped_whole(string json)
    {
        Assert.False(ViewCommand.TryParse(json, out var command));
        Assert.Null(command);
    }

    [Fact]
    public void A_text_longer_than_any_path_is_not_a_folder()
    {
        var json = $$"""{"type":"ocrx:command","command":"saveLogSource","logDir":"{{new string('a', 40_000)}}","inceptionDate":""}""";
        Assert.False(ViewCommand.TryParse(json, out _));
    }

    [Fact]
    public void A_remembered_text_longer_than_an_id_or_a_time_is_dropped()
    {
        var json = $$"""{"type":"ocrx:command","command":"remember","place":"{{new string('1', 300)}}","resetSeen":null}""";
        Assert.False(ViewCommand.TryParse(json, out _));
    }

    private static ViewCommand? Parse(string json)
    {
        Assert.True(ViewCommand.TryParse(json, out var command), json);
        return command;
    }
}
