using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.Page;
using Ocrx.Sdk;
using Ocrx.Sdk.Testing;

namespace ItemTrackerPlugin.Tests;

/// <summary>
/// The plugin's page as OCRX hosts it (SDK page contract): what a page that opens gets, and what the
/// page's requests do. The tracker runs over a scratch data root whose log folder is empty, so nothing
/// of the real ledger or the real game logs is touched.
/// </summary>
public sealed class ItemTrackerPageTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"itrk-page-{Guid.NewGuid():N}");
    private readonly string _logDir;
    private readonly List<string?> _pickedFrom = [];
    private Func<string?> _pick = () => null;

    public ItemTrackerPageTests()
    {
        _logDir = Path.Combine(_root, "LIVE");
        Directory.CreateDirectory(_logDir);
        new AppConfig { LogDir = _logDir }.Save(Path.Combine(_root, "data", "settings.json"));
    }

    private ItemTracker Tracker() => new(
        fixedSet: false,
        pickFolder: (from, _) =>
        {
            lock (_pickedFrom) _pickedFrom.Add(from);
            return Task.FromResult(_pick());
        },
        startTracker: (_, ct) => TrackerHost.StartAsync(Path.Combine(_root, "data"), throwaway: false, ct));

    private static FakePluginServices Services(bool replay = false) => new()
    {
        Engine = new FakePluginServices().Engine with { ReplayMode = replay },
    };

    [Fact]
    public void The_plugin_declares_its_page()
    {
        Assert.True(new ItemTracker(fixedSet: false, startHost: false).HasPage);
    }

    [Fact]
    public async Task A_page_that_opens_gets_the_settings_in_effect_and_what_it_asked_to_remember()
    {
        await using var tracker = Tracker();
        var services = Services();

        await tracker.OnConnectedAsync(services, CancellationToken.None);

        var settings = await Until(() => Kept(services, SettingsMessage.Type));
        Assert.Equal(_logDir, settings["data"]!["logDir"]!.GetValue<string>());
        var memory = await Until(() => Kept(services, PageMemory.Type));
        Assert.Null(memory["data"]!["place"]);
    }

    [Fact]
    public async Task A_replay_feeds_no_page()
    {
        await using var tracker = new ItemTracker(fixedSet: false,
            startTracker: (_, ct) => TrackerHost.StartAsync(Path.Combine(_root, "replay"), throwaway: true, ct));
        var services = Services(replay: true);

        await tracker.OnConnectedAsync(services, CancellationToken.None);
        await Task.Delay(200);

        Assert.Empty(services.SentToPage);
    }

    [Fact]
    public async Task A_request_before_the_tracker_started_is_dropped_and_logged()
    {
        await using var tracker = new ItemTracker(fixedSet: false, startHost: false);
        var services = Services();

        await services.SendPageMessageAsync(tracker, """{"type":"ocrx:command","command":"rescanLogs"}""");

        Assert.Contains(services.Logs, m => m.Contains("has not started yet", StringComparison.Ordinal));
        Assert.Empty(services.SentToPage);
    }

    [Theory]
    [InlineData("""{"type":"ocrx:command","command":"deleteEverything"}""")]
    [InlineData("""{"type":"ocrx:command","command":"setOpenAtStartup","value":false}""")]
    [InlineData("""{"ocrx":"message"}""")]
    public async Task Anything_but_a_known_request_is_logged_and_dropped(string json)
    {
        await using var tracker = new ItemTracker(fixedSet: false, startHost: false);
        var services = Services();

        await services.SendPageMessageAsync(tracker, json);

        Assert.Contains(services.Logs, m => m.Contains("not a known request", StringComparison.Ordinal));
    }

    /// <summary>The picker's answer is a one-shot reply: a page opened later must not refill its field with it.</summary>
    [Fact]
    public async Task Browse_opens_the_native_picker_and_sends_the_folder_back_without_keeping_it()
    {
        await using var tracker = Tracker();
        var services = Services();
        await tracker.OnConnectedAsync(services, CancellationToken.None);
        await Until(() => Kept(services, SettingsMessage.Type));
        _pick = () => @"D:\Games\StarCitizen\LIVE";

        await services.SendPageMessageAsync(tracker, """{"type":"ocrx:command","command":"browseLogDir","logDir":"D:\\Games"}""");

        var picked = await Until(() => Sent(services, SettingsMessage.FolderPickedType));
        Assert.Equal(@"D:\Games\StarCitizen\LIVE", picked["path"]!.GetValue<string>());
        lock (_pickedFrom) Assert.Equal([@"D:\Games"], _pickedFrom);
        Assert.Null(Kept(services, SettingsMessage.FolderPickedType));
    }

    [Fact]
    public async Task A_cancelled_picker_sends_nothing()
    {
        await using var tracker = Tracker();
        var services = Services();
        await tracker.OnConnectedAsync(services, CancellationToken.None);
        await Until(() => Kept(services, SettingsMessage.Type));

        await services.SendPageMessageAsync(tracker, """{"type":"ocrx:command","command":"browseLogDir"}""");
        await Until(() => { lock (_pickedFrom) return _pickedFrom.Count == 1 ? new JsonObject() : null; });
        await Task.Delay(100);

        Assert.Null(Sent(services, SettingsMessage.FolderPickedType));
    }

    /// <summary>One picker at a time: a second Browse while one is open is logged, not queued behind it.</summary>
    [Fact]
    public async Task A_second_browse_while_the_picker_is_open_is_dropped_and_logged()
    {
        var calls = 0;
        var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var close = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var tracker = new ItemTracker(fixedSet: false,
            pickFolder: (_, _) =>
            {
                Interlocked.Increment(ref calls);
                open.TrySetResult();
                return close.Task;
            },
            startTracker: (_, ct) => TrackerHost.StartAsync(Path.Combine(_root, "data"), throwaway: false, ct));
        var services = Services();
        await tracker.OnConnectedAsync(services, CancellationToken.None);
        await Until(() => Kept(services, SettingsMessage.Type));

        await services.SendPageMessageAsync(tracker, """{"type":"ocrx:command","command":"browseLogDir"}""");
        await open.Task;
        await services.SendPageMessageAsync(tracker, """{"type":"ocrx:command","command":"browseLogDir"}""");

        Assert.Contains(services.Logs, m => m.Contains("folder picker is already open", StringComparison.Ordinal));
        close.SetResult(@"D:\SC\LIVE");
        var picked = await Until(() => Sent(services, SettingsMessage.FolderPickedType));
        Assert.Equal(@"D:\SC\LIVE", picked["path"]!.GetValue<string>());
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task A_request_in_a_replay_says_a_replay_has_no_page()
    {
        await using var tracker = new ItemTracker(fixedSet: false, startHost: false);
        var services = Services(replay: true);

        await services.SendPageMessageAsync(tracker, """{"type":"ocrx:command","command":"rescanLogs"}""");

        Assert.Contains(services.Logs, m => m.Contains("a replay has no page", StringComparison.Ordinal));
    }

    /// <summary>The page cannot keep anything itself (browser storage throws in its sandboxed frame).</summary>
    [Fact]
    public async Task What_the_page_asks_to_remember_comes_back_on_its_next_opening_and_after_a_restart()
    {
        await using (var tracker = Tracker())
        {
            var services = Services();
            await tracker.OnConnectedAsync(services, CancellationToken.None);
            await Until(() => Kept(services, PageMemory.Type));

            await services.SendPageMessageAsync(tracker,
                """{"type":"ocrx:command","command":"remember","place":"3058615591","resetSeen":"2026-10-25T18:30:00Z"}""");

            var kept = await Until(() => Kept(services, PageMemory.Type) is { } m && m["data"]!["place"] is not null ? m : null);
            Assert.Equal("3058615591", kept["data"]!["place"]!.GetValue<string>());
            Assert.Equal("2026-10-25T18:30:00Z", kept["data"]!["resetSeen"]!.GetValue<string>());
        }

        await using var restarted = Tracker();
        var again = Services();
        await restarted.OnConnectedAsync(again, CancellationToken.None);

        var memory = await Until(() => Kept(again, PageMemory.Type));
        Assert.Equal("3058615591", memory["data"]!["place"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_request_from_the_settings_tab_runs_and_its_result_is_kept_for_the_page()
    {
        await using var tracker = Tracker();
        var services = Services();
        await tracker.OnConnectedAsync(services, CancellationToken.None);
        await Until(() => Kept(services, SettingsMessage.Type));

        await services.SendPageMessageAsync(tracker, """{"type":"ocrx:command","command":"rescanLogs"}""");

        var settings = await Until(() => Kept(services, SettingsMessage.Type) is { } m && m["data"]!["logsNote"] is not null ? m : null);
        Assert.Equal("The logs were read again.", settings["data"]!["logsNote"]!["text"]!.GetValue<string>());
    }

    [Fact]
    public void The_panel_no_longer_offers_the_window_settings()
    {
        var spec = ItemTracker.BuildSpec(new TrackerOptions { LogDir = "x" });

        Assert.Equal([ItemTracker.LogDirSettingId, ItemTracker.WipeDateSettingId], spec.Fields.Select(f => f.Id));
    }

    /// <summary>Item Tracker 1.1 wrote OpenAtStartup and Theme; such a file still loads.</summary>
    [Fact]
    public void A_settings_file_from_item_tracker_1_1_still_loads()
    {
        var path = Path.Combine(_root, "old-settings.json");
        File.WriteAllText(path, $$"""{ "LogDir": "E:\\SC\\LIVE", "OpenAtStartup": false, "Theme": "dark" }""");

        Assert.Equal(@"E:\SC\LIVE", TrackerOptions.Load(path).LogDir);
    }

    private static JsonNode? Kept(FakePluginServices services, string type) => Last(services.PageState, type);

    private static JsonNode? Sent(FakePluginServices services, string type) => Last(services.SentToPage, type);

    private static JsonNode? Last(IReadOnlyList<string> messages, string type) =>
        messages.Select(m => JsonNode.Parse(m)!).LastOrDefault(m => m["type"]?.GetValue<string>() == type);

    private static async Task<JsonNode> Until(Func<JsonNode?> probe)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (true)
        {
            if (probe() is { } found) return found;
            if (DateTime.UtcNow > deadline) throw new TimeoutException("the page never got the message expected");
            await Task.Delay(20);
        }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException ex)
        {
            // A file still held is left under temp; harmless, but said.
            Console.Error.WriteLine($"ItemTrackerPageTests: left {_root} behind: {ex.Message}");
        }
    }
}
