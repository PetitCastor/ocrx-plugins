using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.Naming;
using ItemTrackerPlugin.Window;

namespace ItemTrackerPlugin.Tests;

/// <summary>The window's Settings tab on the plugin's side, against a stub tracker.</summary>
public sealed class WindowSettingsTests : IDisposable
{
    private const string DefaultLogDir = @"C:\SC\LIVE";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"itrk-winsettings-{Guid.NewGuid():N}");
    private readonly List<string> _posted = [];
    private readonly List<string> _logged = [];
    private readonly List<(string LogDir, DateOnly? Date)> _applied = [];
    private readonly List<WindowTheme> _themes = [];
    private int _settingsChanged;
    private int _logSourceChanged;

    private Func<string, DateOnly?, CancellationToken, Task> _apply;
    private Func<CancellationToken, Task<IReadOnlyList<WikiRefreshCallerPipeline.Failure>>> _refresh =
        _ => Task.FromResult<IReadOnlyList<WikiRefreshCallerPipeline.Failure>>([]);
    private Func<CancellationToken, Task> _rescan = _ => Task.CompletedTask;
    private readonly List<string> _searched = [];
    private Func<string, CancellationToken, DateTimeOffset?> _findLastReset = (_, _) => null;

    public WindowSettingsTests()
    {
        Directory.CreateDirectory(_dir);
        _apply = (dir, date, _) =>
        {
            _applied.Add((dir, date));
            return Task.CompletedTask;
        };
    }

    private string SettingsPath => Path.Combine(_dir, "settings.json");

    private TrackerOptions Options { get; } = new() { LogDir = @"E:\SC\LIVE" };

    private WindowSettings Create(string? settingsPath = null) => new(
        Options,
        settingsPath ?? SettingsPath,
        new WindowSettingsBackend
        {
            ApplyLogSource = (dir, date, ct) => _apply(dir, date, ct),
            Rescan = ct => _rescan(ct),
            RefreshWiki = ct => _refresh(ct),
            WikiTimes = () => (null, null),
            ApplyTheme = _themes.Add,
            SettingsChanged = () => Interlocked.Increment(ref _settingsChanged),
            LogSourceChanged = () => Interlocked.Increment(ref _logSourceChanged),
            FindLastReset = (dir, ct) =>
            {
                lock (_searched) _searched.Add(dir);
                return _findLastReset(dir, ct);
            },
        },
        message => { lock (_posted) _posted.Add(message); },
        message => { lock (_logged) _logged.Add(message); },
        () => DefaultLogDir);

    private JsonNode Last
    {
        get { lock (_posted) return JsonNode.Parse(_posted[^1])!["data"]!; }
    }

    [Fact]
    public async Task Saving_passes_the_folder_and_the_date_then_says_it_rebuilt()
    {
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: @"  D:\SC\LIVE ", InceptionDate: "2026-11-20"));

        Assert.Equal([(@"D:\SC\LIVE", (DateOnly?)new DateOnly(2026, 11, 20))], _applied);
        Assert.Equal(1, _settingsChanged);
        Assert.Equal(1, _logSourceChanged);
        Assert.False(Last["rebuilding"]!.GetValue<bool>());
        Assert.False(Last["logsNote"]!["error"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_blank_folder_finds_it_and_a_blank_date_reads_everything()
    {
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: " ", InceptionDate: ""));

        Assert.Equal([(DefaultLogDir, (DateOnly?)null)], _applied);
    }

    [Fact]
    public async Task A_date_that_is_not_one_saves_nothing_and_says_why()
    {
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "", InceptionDate: "11/20/2026"));

        Assert.Empty(_applied);
        Assert.True(Last["logsNote"]!["error"]!.GetValue<bool>());
        Assert.Contains("is not a date", Last["logsNote"]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_folder_that_does_not_exist_is_reported_in_the_tab()
    {
        _apply = (dir, _, _) => throw new DirectoryNotFoundException($"Log directory does not exist: {dir}");
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: @"Z:\nowhere", InceptionDate: ""));

        Assert.False(Last["rebuilding"]!.GetValue<bool>());
        Assert.True(Last["logsNote"]!["error"]!.GetValue<bool>());
        Assert.Contains(@"Z:\nowhere", Last["logsNote"]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_tab_sees_the_rebuild_running_and_a_second_save_meanwhile_is_dropped()
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _apply = async (dir, date, _) =>
        {
            _applied.Add((dir, date));
            started.TrySetResult();
            await release.Task;
        };
        await using var settings = Create();

        var first = settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "a", InceptionDate: ""));
        await started.Task;
        Assert.True(Last["rebuilding"]!.GetValue<bool>());

        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "b", InceptionDate: ""));
        release.SetResult();
        await first;

        Assert.Equal(["a"], _applied.Select(a => a.LogDir));
        Assert.False(Last["rebuilding"]!.GetValue<bool>());
    }

    /// <summary>
    /// Whatever goes wrong in a save, the tab must not be left "rebuilding" with Save switched off until
    /// the plugin restarts, and the page must hear that its save ended.
    /// </summary>
    [Fact]
    public async Task A_save_that_fails_in_an_unexpected_way_still_ends()
    {
        _apply = (_, _, _) => throw new InvalidOperationException("the store is locked");
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "a", InceptionDate: "", Request: 41));

        Assert.False(Last["rebuilding"]!.GetValue<bool>());
        Assert.True(Last["logsNote"]!["error"]!.GetValue<bool>());
        Assert.Equal(41, Last["savedRequest"]!.GetValue<int>());

        _apply = (dir, date, _) =>
        {
            _applied.Add((dir, date));
            return Task.CompletedTask;
        };
        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "b", InceptionDate: "", Request: 42));
        Assert.Equal(["b"], _applied.Select(a => a.LogDir));
    }

    [Theory]
    [InlineData("2026-11-20", false)]
    [InlineData("not a date", true)]
    public async Task Every_save_hands_back_its_number_when_it_ends(string date, bool error)
    {
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "a", InceptionDate: date, Request: 7));

        Assert.Equal(7, Last["savedRequest"]!.GetValue<int>());
        Assert.Equal(error, Last["logsNote"]!["error"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_save_dropped_behind_a_running_rebuild_says_so_with_its_number()
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _apply = async (_, _, _) =>
        {
            started.TrySetResult();
            await release.Task;
        };
        await using var settings = Create();

        var first = settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "a", InceptionDate: "", Request: 1));
        await started.Task;
        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "b", InceptionDate: "", Request: 2));

        Assert.Equal(2, Last["savedRequest"]!.GetValue<int>());
        Assert.True(Last["logsNote"]!["error"]!.GetValue<bool>());
        Assert.True(Last["rebuilding"]!.GetValue<bool>());

        release.SetResult();
        await first;
        Assert.Equal(1, Last["savedRequest"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_refresh_that_fails_in_an_unexpected_way_gives_the_button_back()
    {
        _refresh = _ => throw new OperationCanceledException("the wiki client gave up");
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.RefreshWiki));

        Assert.False(Last["refreshing"]!.GetValue<bool>());
        Assert.True(Last["namesNote"]!["error"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_wiki_refresh_that_fails_says_which_part_and_keeps_the_tracker_going()
    {
        _refresh = _ => Task.FromResult<IReadOnlyList<WikiRefreshCallerPipeline.Failure>>(
            [new WikiRefreshCallerPipeline.Failure("item names", new HttpRequestException("offline"))]);
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.RefreshWiki));

        Assert.False(Last["refreshing"]!.GetValue<bool>());
        Assert.True(Last["namesNote"]!["error"]!.GetValue<bool>());
        Assert.Contains("item names: offline", Last["namesNote"]!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(_logged, l => l.Contains("offline", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_wiki_refresh_that_succeeds_says_so()
    {
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.RefreshWiki));

        Assert.False(Last["namesNote"]!["error"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_rescan_reads_the_logs_and_says_so()
    {
        var rescans = 0;
        _rescan = _ =>
        {
            rescans++;
            return Task.CompletedTask;
        };
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.RescanLogs));

        Assert.Equal(1, rescans);
        Assert.Equal("The logs were read again.", Last["logsNote"]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_theme_is_saved_applied_and_told_to_the_panel()
    {
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SetTheme, Theme: "light"));

        Assert.Equal([WindowTheme.Light], _themes);
        Assert.Equal(WindowTheme.Light, TrackerOptions.Load(SettingsPath).Theme);
        Assert.Equal(1, _settingsChanged);
        Assert.Equal("light", Last["theme"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_unknown_theme_changes_nothing()
    {
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SetTheme, Theme: "purple"));

        Assert.Empty(_themes);
        Assert.Equal(0, _settingsChanged);
        Assert.Equal("system", Last["theme"]!.GetValue<string>());
    }

    [Fact]
    public async Task Open_at_startup_is_saved_and_told_to_the_panel()
    {
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SetOpenAtStartup, Open: false));

        Assert.False(TrackerOptions.Load(SettingsPath).OpenAtStartup);
        Assert.False(Last["openAtStartup"]!.GetValue<bool>());
        Assert.Equal(1, _settingsChanged);
    }

    // A null character makes the save throw ArgumentException, which is neither of the IO failures the
    // handlers used to expect: the page must still hear back what is in effect.
    private string UnwritableSettingsPath => Path.Combine(_dir, "bad\0settings.json");

    [Fact]
    public async Task Open_at_startup_that_cannot_be_saved_in_any_way_still_tells_the_page()
    {
        await using var settings = Create(UnwritableSettingsPath);
        var before = _posted.Count;

        await settings.Accept(new ViewCommand(ViewCommandKind.SetOpenAtStartup, Open: false));

        Assert.True(_posted.Count > before, "the page is told what is in effect");
        Assert.True(Last["openAtStartup"]!.GetValue<bool>(), "the value kept, not the one asked for");
        Assert.Contains(_logged, m => m.Contains("could not save open at startup", StringComparison.Ordinal));
        Assert.Equal(0, _settingsChanged);
    }

    [Fact]
    public async Task A_theme_that_cannot_be_saved_in_any_way_is_still_applied_for_this_run()
    {
        await using var settings = Create(UnwritableSettingsPath);

        await settings.Accept(new ViewCommand(ViewCommandKind.SetTheme, Theme: "dark"));

        Assert.Equal([WindowTheme.Dark], _themes);
        Assert.Equal("dark", Last["theme"]!.GetValue<string>());
        Assert.Contains(_logged, m => m.Contains("could not save the window theme", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stopping_cancels_what_runs_and_waits_for_it()
    {
        var cancelled = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _refresh = async ct =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                cancelled.TrySetResult();
            }
            return [];
        };
        var settings = Create();

        var running = settings.Accept(new ViewCommand(ViewCommandKind.RefreshWiki));
        await started.Task;
        await settings.DisposeAsync();

        Assert.True(cancelled.Task.IsCompleted);
        Assert.True(running.IsCompletedSuccessfully);
        Assert.Equal(TaskStatus.RanToCompletion, settings.Accept(new ViewCommand(ViewCommandKind.RescanLogs)).Status);
    }

    private static readonly DateTimeOffset ResetAt = DateTimeOffset.Parse("2026-11-13T14:25:59.796Z");

    [Fact]
    public async Task The_last_reset_is_sent_as_the_day_the_date_field_takes()
    {
        _findLastReset = (_, _) => ResetAt;
        await using var settings = Create();

        await settings.FindLastReset();

        Assert.Equal([@"E:\SC\LIVE"], _searched);
        Assert.Equal("2026-11-13", Last["lastReset"]!.GetValue<string>());
        Assert.False(Last["findingReset"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_blank_log_folder_is_searched_where_the_tracker_finds_it()
    {
        Options.LogDir = " ";
        await using var settings = Create();

        await settings.FindLastReset();

        Assert.Equal([DefaultLogDir], _searched);
        Assert.Null(Last["lastReset"]);
    }

    [Fact]
    public async Task The_tab_sees_the_search_running()
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _findLastReset = (_, _) =>
        {
            started.TrySetResult();
            release.Task.Wait();
            return ResetAt;
        };
        await using var settings = Create();

        var running = settings.FindLastReset();
        Assert.True(Last["findingReset"]!.GetValue<bool>(), "said before the search reaches the pool");
        await started.Task;

        release.SetResult();
        await running;
        Assert.False(Last["findingReset"]!.GetValue<bool>());
        Assert.Equal("2026-11-13", Last["lastReset"]!.GetValue<string>());
    }

    /// <summary>A save can change the folder, and a rescan can read a reset the game just logged.</summary>
    [Fact]
    public async Task A_save_and_a_rescan_each_look_for_the_last_reset_again()
    {
        using var searches = new SemaphoreSlim(0);
        _findLastReset = (_, _) =>
        {
            searches.Release();
            return null;
        };
        await using var settings = Create();

        await settings.Accept(new ViewCommand(ViewCommandKind.SaveLogSource, LogDir: "a", InceptionDate: ""));
        Assert.True(await searches.WaitAsync(TimeSpan.FromSeconds(10)), "no search after the save");

        await settings.Accept(new ViewCommand(ViewCommandKind.RescanLogs));
        Assert.True(await searches.WaitAsync(TimeSpan.FromSeconds(10)), "no search after the rescan");
    }

    [Fact]
    public async Task A_search_that_fails_keeps_the_reset_found_before_and_says_why_in_the_log()
    {
        var fail = false;
        _findLastReset = (_, _) => fail ? throw new IOException("the disk went away") : ResetAt;
        await using var settings = Create();
        await settings.FindLastReset();

        fail = true;
        await settings.FindLastReset();

        Assert.Equal("2026-11-13", Last["lastReset"]!.GetValue<string>());
        Assert.True(Last["resetSearchFailed"]!.GetValue<bool>());
        Assert.False(Last["findingReset"]!.GetValue<bool>());
        lock (_logged) Assert.Contains(_logged, l => l.Contains("the disk went away", StringComparison.Ordinal));
    }

    /// <summary>Each search reads the folder only when its turn comes, so a third one would find what the second does.</summary>
    [Fact]
    public async Task A_search_asked_for_while_another_already_waits_is_dropped()
    {
        var release = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        _findLastReset = (_, _) =>
        {
            started.TrySetResult();
            release.Task.Wait();
            return ResetAt;
        };
        await using var settings = Create();

        var first = settings.FindLastReset();
        await started.Task;
        var second = settings.FindLastReset();
        var third = settings.FindLastReset();
        Assert.True(third.IsCompleted);

        release.SetResult();
        await Task.WhenAll(first, second);
        lock (_searched) Assert.Equal(2, _searched.Count);
        Assert.False(Last["findingReset"]!.GetValue<bool>(), "both searches ended");
    }

    [Fact]
    public async Task A_new_folder_drops_the_reset_found_in_the_old_one_at_once()
    {
        _findLastReset = (_, _) => ResetAt;
        await using var settings = Create();
        await settings.FindLastReset();
        Assert.Equal("2026-11-13", Last["lastReset"]!.GetValue<string>());

        var release = new TaskCompletionSource();
        _findLastReset = (_, _) =>
        {
            release.Task.Wait();
            return null;
        };
        Options.LogDir = @"F:\Other\LIVE";
        var running = settings.FindLastReset();

        Assert.Null(Last["lastReset"]);
        Assert.True(Last["findingReset"]!.GetValue<bool>());
        release.SetResult();
        await running;
    }

    [Fact]
    public async Task A_reset_found_for_a_folder_no_longer_in_effect_is_not_shown()
    {
        _findLastReset = (_, _) =>
        {
            // The folder changes while the old one is being read.
            Options.LogDir = @"F:\Other\LIVE";
            return ResetAt;
        };
        await using var settings = Create();

        await settings.FindLastReset();

        Assert.Null(Last["lastReset"]);
    }

    [Fact]
    public async Task Stopping_ends_a_running_search_and_the_one_waiting_behind_it()
    {
        var started = new TaskCompletionSource();
        _findLastReset = (_, ct) =>
        {
            started.TrySetResult();
            ct.WaitHandle.WaitOne();
            ct.ThrowIfCancellationRequested();
            return null;
        };
        var settings = Create();

        var running = settings.FindLastReset();
        await started.Task;
        var waiting = settings.FindLastReset();
        await settings.DisposeAsync();

        Assert.True(running.IsCompletedSuccessfully);
        Assert.True(waiting.IsCompletedSuccessfully);
        lock (_logged) Assert.Contains(_logged, l => l.Contains("stopped with the plugin", StringComparison.Ordinal));
        Assert.Equal(TaskStatus.RanToCompletion, settings.FindLastReset().Status);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException ex)
        {
            // A leftover under the temp folder is harmless; say so rather than fail the run.
            Console.Error.WriteLine($"WindowSettingsTests: left {_dir} behind: {ex.Message}");
        }
    }
}
