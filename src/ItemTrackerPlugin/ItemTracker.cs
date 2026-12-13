using System.Globalization;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.Ingest;
using ItemTrackerPlugin.Naming;
using ItemTrackerPlugin.Overlay;
using ItemTrackerPlugin.Page;
using ItemTrackerPlugin.Reconcile;
using ItemTrackerPlugin.Screen;
using Microsoft.Data.Sqlite;
using Ocrx.Sdk;

namespace ItemTrackerPlugin;

/// <summary>
/// The OCRX side of the tracker. The ledger comes from Game.log, followed by
/// <see cref="LogWatchService"/> on its own loop; this class starts that loop, carries its two
/// settings to and from the engine's Settings panel, and turns the inventory screens into
/// observations (<see cref="ScreenReader"/>), which it stores for the reconciliation the ledger
/// snapshot runs (<see cref="Reconciler"/>). What the user sees comes from two places: the in-game
/// status line while an inventory screen is open (<see cref="InventoryStatus"/>, drawn by the SDK
/// overlay), and the plugin's page (<c>view/</c>), which OCRX shows inside its own window and which this
/// class feeds through the SDK page bridge (<see cref="PageChannel"/>). The page's Settings tab
/// (<see cref="PageSettings"/>) edits the same settings as the engine's panel and holds the actions the
/// panel has no control for: refreshing the wiki names and rescanning the logs. An engine older than
/// 3.0.0 shows no page: the tracker, the in-game line and the panel's two settings keep working.
/// </summary>
public sealed class ItemTracker : IOcrxPlugin, IAsyncDisposable
{
    /// <summary>Opaque to the engine, which forwards each back untouched on a user edit.</summary>
    internal const string LogDirSettingId = "logDir";
    internal const string WipeDateSettingId = "wipeDate";

    private const string WipeDateFormat = "yyyy-MM-dd";

    private static readonly TimeSpan StartRetryGap = TimeSpan.FromSeconds(30);

    /// <summary>How long the end of the run waits for messages still on their way to the page.</summary>
    private static readonly TimeSpan PageDrainWait = TimeSpan.FromSeconds(5);

    private TrackerHost? _host;
    private DateTime _nextStartAttempt;
    private int _republishSettings;

    public string Name => "ItemTrackerPlugin";

    /// <summary>The page in <c>view/</c>, shown by OCRX 3.0.0 and later; an older engine ignores it.</summary>
    public bool HasPage => true;

    private readonly ScreenReader _screen;
    private readonly bool _fixedSet;
    private IReadOnlyList<RoiSubscription> _rois;
    private ItemClassResolver? _classes;
    private int _classesGeneration;
    private readonly bool _startHost;
    private int _leaveTicks;
    private string? _lastShown;
    private int? _lastQuantity;
    private readonly InventoryStatus _status = new();
    private readonly Func<string?, CancellationToken, Task<string?>> _pickFolder;
    private readonly Func<bool, CancellationToken, Task<TrackerHost>> _startTracker;
    private PageChannel? _page;
    private PageMemory? _memory;
    private ViewFeed? _feed;
    private PageSettings? _settings;
    private int _picking;

    /// <summary>Set once the run ends: a page request or a picker that closes after that writes nothing.</summary>
    private volatile bool _stopping;

    /// <summary>Keeps what it read from rotated logs, so the Settings tab's search for the last reset
    /// rereads only the live log.</summary>
    private readonly CharacterResetFinder _resetFinder = new();
    private bool _pageStarted;
    private (DateTimeOffset Built, string? Id, StationStatus? Value)? _stationCache;
    private string? _openedId;
    private DateTime _openedCheckedAt;
    private DateTime _nextRebuild;

    private static readonly TimeSpan OpenedLookupGap = TimeSpan.FromSeconds(1);

    /// <summary>The fewest seconds between rebuilds asked for by what the screen showed.</summary>
    private static readonly TimeSpan RebuildGap = TimeSpan.FromSeconds(3);

    /// <summary>Ticks in a row that must want the headers alone before an inventory screen's set is
    /// dropped, so one misread header does not cost two subscription round trips.</summary>
    private const int LeaveAfterTicks = 3;

    public ItemTracker() : this(fixedSet: false)
    {
    }

    /// <param name="fixedSet">Subscribe every region from the first tick and never switch. A replay
    /// feeds frames faster than a changed set can take effect (seven ticks in the 11-frame kiosk
    /// corpus), so its expectations need the full set from the start. It costs about 150 ms per
    /// scan against 50 ms for the headers alone, which is why live use switches.</param>
    /// <param name="startHost">False keeps the ledger from starting, for tests of the screen side.</param>
    /// <param name="pickFolder">Shows the folder picker the page's "Browse" button asks for, from a
    /// folder, and returns the one picked or null; the native <see cref="FolderPicker"/> unless a test
    /// stands in for it.</param>
    /// <param name="startTracker">Starts the ledger, given whether the engine is replaying; the real data
    /// root (a throwaway one in a replay) unless a test gives it a scratch one.</param>
    internal ItemTracker(
        bool fixedSet,
        bool startHost = true,
        Func<string?, CancellationToken, Task<string?>>? pickFolder = null,
        Func<bool, CancellationToken, Task<TrackerHost>>? startTracker = null)
    {
        _startTracker = startTracker ?? TrackerHost.StartAsync;
        _fixedSet = fixedSet;
        _startHost = startHost;
        _pickFolder = pickFolder ?? FolderPicker.PickAsync;
        _rois = fixedSet ? ScreenRois.For(ScreenContext.Kiosk) : ScreenRois.Idle;
        _screen = new ScreenReader(CurrentClasses);
    }

    /// <summary>
    /// The current set: the two headers until an inventory screen is up, then what that screen
    /// needs. The SDK reads it on every connect, so a reconnect resumes with the set in effect.
    /// </summary>
    public IReadOnlyList<RoiSubscription> Rois => _rois;

    /// <summary>Replaces the lookup of the open station, for tests of the status line.</summary>
    internal Func<StationStatus?>? StationSource { get; set; }

    /// <summary>A region that fails on one tick must not hide the rest; the reader checks each.</summary>
    public RoiErrorPolicy ErrorPolicy => RoiErrorPolicy.SkipErrored;

    /// <summary>
    /// Retries a failed start (see <see cref="StartAndPublishAsync"/>), then reads the screen. The
    /// header decides which regions are subscribed; a changed set applies from the next tick, so the
    /// tick that first shows a screen reads nothing of it.
    /// </summary>
    public async Task OnTickAsync(TickContext ctx, CancellationToken ct)
    {
        if (_startHost && _host is null && DateTime.UtcNow >= _nextStartAttempt)
            await StartAndPublishAsync(ctx.Services, ct);

        // A character reset moved the wipe date from an ingest pass; show it in the settings panel.
        if (_host is { } host && Interlocked.Exchange(ref _republishSettings, 0) == 1)
            await ctx.Services.PublishSettingsAsync(BuildSpec(host.Options), ct);

        if (ScreenReader.ReadHeader(ctx.Tick) is not { } header) return;

        Observe(ctx, _screen.Read(ctx.Tick, header));
        ShowStatus(ctx, header);

        var wanted = ScreenRois.For(header.Context);
        if (_fixedSet || ReferenceEquals(wanted, _rois))
        {
            _leaveTicks = 0;
            return;
        }

        if (ReferenceEquals(wanted, ScreenRois.Idle) && ++_leaveTicks < LeaveAfterTicks) return;

        _leaveTicks = 0;
        var previous = _rois;
        _rois = wanted;
        try
        {
            await ctx.Services.UpdateRoisAsync(wanted, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The engine still has the old set; remember that so the next tick asks again. A
            // reconnect needs no help: the SDK re-reads Rois, which is the set wanted.
            _rois = previous;
            ctx.Services.Log($"ItemTrackerPlugin: could not switch regions, retrying: {ex.Message}");
        }
    }

    /// <summary>
    /// The status line on the overlay while a kiosk or a ship locker is up, cleared when it is not. Only
    /// a change is emitted: the overlay shows each record as it arrives and keeps it until the next.
    /// </summary>
    private void ShowStatus(TickContext ctx, ScreenHeader header)
    {
        var page = header.Context is ScreenContext.Kiosk or ScreenContext.ShipStorage ? ScreenReader.ReadPage(ctx.Tick) : null;
        if (!_status.Next(header, page, ctx.Tick.Timestamp, () => CurrentStation(ctx.Services), out var line)) return;

        if (line is null)
            ctx.Services.EmitCleared(ctx.Tick.Timestamp, Name);
        else
            ctx.Services.Emit(StatusRecord.Show(line, ctx.Tick.Timestamp, Name));
    }

    /// <summary>
    /// The station the log last said was opened, with its states from the latest snapshot. A tick comes
    /// many times a second, so the open-line lookup (a store read) runs at most once a second, and the
    /// states are rebuilt only when that id or the snapshot changed.
    /// </summary>
    private StationStatus? CurrentStation(IPluginServices services)
    {
        if (StationSource is { } injected) return injected();
        if (_host is null) return null;

        var now = DateTime.UtcNow;
        if (now - _openedCheckedAt >= OpenedLookupGap)
        {
            _openedCheckedAt = now;
            try
            {
                _openedId = ReconcileSources.LatestOpened(_host.Db);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                services.Log($"ItemTrackerPlugin: could not find the open station: {ex.Message}");
            }
        }

        var snapshot = _host.State.Current;
        if (_stationCache is { } cached && cached.Built == snapshot.BuiltAt && cached.Id == _openedId) return cached.Value;

        StationStatus? status = null;
        if (_openedId is { } id)
        {
            var reconciliation = snapshot.Reconciliation ?? Reconciliation.Empty;
            status = new StationStatus(
                id,
                snapshot.Resolver?.Places.ByLocationId(id)?.Name ?? snapshot.Resolver?.PlaceLabel(id) ?? id,
                reconciliation.At(id),
                reconciliation.Pages.Where(p => p.LocationId == id).ToList());
        }

        _stationCache = (snapshot.BuiltAt, _openedId, status);
        return status;
    }

    /// <summary>
    /// A hovered item stays hovered for many ticks, so live use emits when what is shown changes,
    /// not on every tick. A replay emits every frame: each is its own observation there.
    /// </summary>
    private void Observe(TickContext ctx, ScreenObservation? observation)
    {
        if (observation is null)
        {
            _lastShown = null;
            return;
        }

        var shown = $"{observation.Panel}|{observation.ShipModel}|{observation.Tooltip.Name}|{observation.Page}";
        var unchanged = shown == _lastShown && (observation.Quantity is null || observation.Quantity == _lastQuantity);
        if (!_fixedSet && unchanged) return;

        _lastQuantity = shown == _lastShown ? observation.Quantity ?? _lastQuantity : observation.Quantity;
        _lastShown = shown;
        ctx.Services.Emit(ScreenRecord.From(observation, ctx.Tick.Timestamp, ctx.Tick.FrameSeq, Name));
        Store(ctx, observation);
    }

    /// <summary>
    /// Keeps the observation for the next rebuild of the ledger snapshot. The time is the read's, not
    /// the tick's: a replay tick carries replay time, and a replay writes to its own throwaway store.
    /// A failed write costs one observation, never the tick.
    /// </summary>
    private void Store(TickContext ctx, ScreenObservation observation)
    {
        if (_host is null) return;

        try
        {
            ObservationStore.Add(_host.Db, observation, DateTimeOffset.UtcNow);
            RequestRebuild(_host, ctx.Services);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ctx.Services.Log($"ItemTrackerPlugin: could not store an observation: {ex.Message}");
        }
    }

    /// <summary>
    /// What the screen showed changes the states, but no log line follows it, so nothing else would
    /// rebuild the snapshot the status line and the view read. A throttled rebuild off the tick thread; a
    /// replay has no use for one.
    /// </summary>
    private void RequestRebuild(TrackerHost host, IPluginServices services)
    {
        if (services.Engine.ReplayMode || DateTime.UtcNow < _nextRebuild) return;

        _nextRebuild = DateTime.UtcNow + RebuildGap;
        _ = Task.Run(() =>
        {
            try
            {
                host.State.Rebuild();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                services.Log($"ItemTrackerPlugin: could not rebuild after a screen read: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// The game's item names, loaded once the log folder is known. Built on the tick thread but forgotten
    /// from the page's Settings tab too (<see cref="ForgetClasses"/>): one built from a folder that
    /// changed meanwhile is used for this read and not kept.
    /// </summary>
    private ItemClassResolver? CurrentClasses()
    {
        var kept = Volatile.Read(ref _classes);
        if (kept is not null || _host is null) return kept;

        var generation = Volatile.Read(ref _classesGeneration);
        var built = new ItemClassResolver(GameLocalization.Load(_host.Options.LogDir));
        if (Volatile.Read(ref _classesGeneration) == generation) Interlocked.CompareExchange(ref _classes, built, null);
        return built;
    }

    /// <summary>The log folder may have moved: the next read loads the item names again.</summary>
    private void ForgetClasses()
    {
        Interlocked.Increment(ref _classesGeneration);
        Volatile.Write(ref _classes, null);
    }

    /// <summary>
    /// Starts ingestion on the first connect, then publishes the settings. The first connect follows
    /// process start at once — plugin start is not gated on the game, only frames are — and it is
    /// the earliest point at which the plugin knows whether the engine is replaying a corpus, which
    /// decides between the real store and a throwaway one. Later connects reuse what is running.
    /// </summary>
    public Task OnConnectedAsync(IPluginServices services, CancellationToken ct) => StartAndPublishAsync(services, ct);

    /// <summary>
    /// A start that fails — the standalone tracker still holding the store being imported, say — is
    /// logged and tried again from a later tick, so the ledger does not stay dead until the engine
    /// restarts. The SDK would only print the failure and carry on without it.
    /// </summary>
    private async Task StartAndPublishAsync(IPluginServices services, CancellationToken ct)
    {
        if (_host is null)
        {
            try
            {
                _host = await _startTracker(services.Engine.ReplayMode, ct);
                _host.Options.InceptionDateFollowed += () =>
                {
                    Interlocked.Exchange(ref _republishSettings, 1);
                    _settings?.Publish();
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _nextStartAttempt = DateTime.UtcNow + StartRetryGap;
                services.Log($"ItemTrackerPlugin: the tracker did not start, retrying in {StartRetryGap.TotalSeconds:0} s: {ex.Message}");
                return;
            }
        }

        StartPageOnce(_host, services);
        await services.PublishSettingsAsync(BuildSpec(_host.Options), ct);
    }

    /// <summary>
    /// Feeds the page, once per run, after the first successful start: the view document on every
    /// snapshot rebuild and the Settings tab's state on every change, both kept by the SDK and replayed to
    /// a page that opens later (first open, reload, pop-out, a page still open across a reconnect). A
    /// replay has no page to feed.
    /// </summary>
    private void StartPageOnce(TrackerHost host, IPluginServices services)
    {
        if (_pageStarted || services.Engine.ReplayMode) return;
        _pageStarted = true;

        var page = new PageChannel(services);
        _memory = new PageMemory(Path.Combine(host.DataRoot, PageMemory.FileName));
        page.Post(_memory.Message());
        _page = page;
        _feed = new ViewFeed(host.State, page.Post, services.Log);

        var settings = new PageSettings(host.Options, host.SettingsPath, Backend(host), page.Post, services.Log);
        Volatile.Write(ref _settings, settings);
        settings.Publish();
        _ = settings.FindLastReset();
    }

    /// <summary>
    /// A request from the page's Settings tab (<see cref="ViewCommand"/>). The page is the user's input,
    /// relayed by the engine unread, so anything that is not a known request is logged and dropped. The
    /// SDK hands page messages over one at a time, so nothing here waits for the work: a rebuild runs on
    /// the pool and answers through the Settings tab's state, and the folder picker answers once closed.
    /// </summary>
    public Task OnPageMessage(string json, IPluginServices services, CancellationToken ct)
    {
        if (!ViewCommand.TryParse(json, out var command) || command is null)
        {
            services.Log("ItemTrackerPlugin: ignoring a message from the page that is not a known request.");
            return Task.CompletedTask;
        }

        if (_stopping) return Task.CompletedTask;
        if (services.Engine.ReplayMode)
        {
            services.Log($"ItemTrackerPlugin: ignoring a request from the page ({command.Kind}): a replay has no page.");
            return Task.CompletedTask;
        }
        if (Volatile.Read(ref _settings) is not { } settings || _page is not { } page)
        {
            services.Log($"ItemTrackerPlugin: ignoring a request from the page ({command.Kind}): the tracker has not started yet.");
            return Task.CompletedTask;
        }

        switch (command.Kind)
        {
            case ViewCommandKind.BrowseLogDir:
                _ = BrowseLogDirAsync(command.LogDir, page, services);
                break;
            case ViewCommandKind.Remember:
                Remember(new PageMemoryState(command.Place, command.ResetSeen), page, services);
                break;
            default:
                _ = settings.Accept(command);
                break;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Kept for the page's next opening, and posted as its current state so a reload or a pop-out opened
    /// meanwhile starts from it too. A write that fails keeps it for this run only.
    /// </summary>
    private void Remember(PageMemoryState state, PageChannel page, IPluginServices services)
    {
        if (_memory is not { } memory) return;
        try
        {
            memory.Save(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            services.Log($"ItemTrackerPlugin: could not keep the page's place for its next opening: {ex.Message}");
        }

        page.Post(PageMemory.Message(state));
    }

    /// <summary>
    /// One picker at a time: a second click while one is open is dropped (and logged), not queued. The answer is a
    /// one-shot message, so a page opened later never refills its field with an old pick. Not tied to
    /// the session token: a reconnect while the picker is open still delivers the pick to the page.
    /// </summary>
    private async Task BrowseLogDirAsync(string? from, PageChannel page, IPluginServices services)
    {
        if (Interlocked.Exchange(ref _picking, 1) == 1)
        {
            services.Log("ItemTrackerPlugin: the folder picker is already open; ignoring another Browse.");
            return;
        }
        try
        {
            if (await _pickFolder(from, CancellationToken.None) is { Length: > 0 } picked && !_stopping)
                page.Send(SettingsMessage.FolderPicked(picked));
        }
        catch (Exception ex)
        {
            services.Log($"ItemTrackerPlugin: the folder picker failed: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _picking, 0);
        }
    }

    /// <summary>The page's Settings tab, wired to the running tracker.</summary>
    private PageSettingsBackend Backend(TrackerHost host) => new()
    {
        ApplyLogSource = (logDir, date, ct) =>
            host.Options.ApplyLogSourceAsync(logDir, date, host.Watcher, host.SettingsPath, ct),
        Rescan = ct => host.Watcher.RebuildNowAsync(ct),
        RefreshWiki = ct => WikiRefreshCallerPipeline.RunAsync(
            () => host.State.Names.RefreshAsync(ct: ct),
            () => host.Places.RefreshAsync(ct: ct),
            host.Watcher.RequestPlaceResolution,
            host.State.Rebuild,
            ct),
        WikiTimes = () => (host.State.Names.LastRefresh(), host.Places.LastRefresh()),
        // The panel is republished from the next tick: the SDK's services belong to the host loop.
        SettingsChanged = () => Interlocked.Exchange(ref _republishSettings, 1),
        // The game's item names are read from the log folder's install; the next read reloads them.
        LogSourceChanged = ForgetClasses,
        FindLastReset = _resetFinder.Latest,
    };

    /// <summary>
    /// Applies an edit to the log folder or the wipe date through the tracker's own "Save and
    /// rebuild" path, which persists, wipes and re-reads the logs. An edit the tracker cannot use is
    /// logged and dropped; the republished spec then shows the values still in effect. Item Tracker 1.1's
    /// "Open window at startup" and "Window theme" are gone with its window: an edit of either, from a
    /// panel still showing the old spec, is ignored like any id the tracker does not know.
    /// </summary>
    public async Task OnApplySettings(ApplySettings apply, IPluginServices services, CancellationToken ct)
    {
        if (_host is null) return;

        try
        {
            await ApplyPanelEditsAsync(_host, apply, services, ct);
        }
        finally
        {
            // The page's Settings tab shows the same values: whatever the panel changed, it changed there,
            // the log folder included, whose last reset is looked for again.
            _settings?.Publish();
            _ = _settings?.FindLastReset();
        }
    }

    private async Task ApplyPanelEditsAsync(TrackerHost host, ApplySettings apply, IPluginServices services, CancellationToken ct)
    {
        var options = host.Options;
        var logDirEdit = apply.Values.FirstOrDefault(v => v.Id == LogDirSettingId);
        var wipeDateEdit = apply.Values.FirstOrDefault(v => v.Id == WipeDateSettingId);
        if (logDirEdit is null && wipeDateEdit is null) return;

        var logDir = logDirEdit is null ? options.LogDir
            : string.IsNullOrWhiteSpace(logDirEdit.Value) ? LogFileLocator.DefaultLogDir
            : logDirEdit.Value.Trim();

        var wipeDate = options.InceptionDate is { } current ? DateOnly.FromDateTime(current.DateTime) : (DateOnly?)null;
        if (wipeDateEdit is not null)
        {
            if (!TryParseWipeDate(wipeDateEdit.Value, out wipeDate))
            {
                services.Log($"ItemTrackerPlugin: ignoring wipe date '{wipeDateEdit.Value}'; expected {WipeDateFormat} or blank.");
                await services.PublishSettingsAsync(BuildSpec(options), ct);
                return;
            }
        }

        try
        {
            await options.ApplyLogSourceAsync(logDir, wipeDate, host.Watcher, host.SettingsPath, ct);
        }
        catch (DirectoryNotFoundException ex)
        {
            services.Log($"ItemTrackerPlugin: {ex.Message}");
        }
        finally
        {
            // After the source changed, not before: a read in between would rebuild the names from the
            // old folder and keep them, as the generation had not moved yet. The page's save does the same.
            ForgetClasses();
        }

        await services.PublishSettingsAsync(BuildSpec(options), ct);
    }

    internal static bool TryParseWipeDate(string value, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (!DateOnly.TryParseExact(value.Trim(), WipeDateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;

        date = parsed;
        return true;
    }

    /// <summary>
    /// Field order, labels and help match the shipped settings-spec.json, which is what the panel
    /// shows before the plugin first connects; only the values here are live.
    /// </summary>
    internal static SettingsSpec BuildSpec(TrackerOptions options) =>
        new([
            new SettingsField(
                Id: LogDirSettingId,
                Label: "Game log folder",
                Type: SettingsFieldType.String,
                Value: options.LogDir,
                Help: "The Star Citizen channel folder that holds Game.log, such as the LIVE folder of the install. Blank finds it automatically. Changing it rebuilds the ledger from the logs.",
                Group: "Logs"),
            new SettingsField(
                Id: WipeDateSettingId,
                Label: "Inception date",
                Type: SettingsFieldType.String,
                Value: options.InceptionDate?.ToString(WipeDateFormat, CultureInfo.InvariantCulture) ?? "",
                Help: "yyyy-MM-dd, such as the day of the last wipe. Everything logged before it is ignored. Blank reads the whole history. Changing it rebuilds the ledger from the logs. On OCRX 3.0.0 and later, the Settings tab of Item Tracker's page has a date picker for it.",
                Group: "Logs"),
        ]);

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        // First: a rebuild it started writes to the store the host is about to close.
        if (_settings is not null) await _settings.DisposeAsync();
        _feed?.Dispose();
        // What was handed to the page before the store closes is written (or dropped) first.
        if (_page is not null)
        {
            try
            {
                await _page.Drained.WaitAsync(PageDrainWait);
            }
            catch (TimeoutException)
            {
                // A write stuck on a pipe that is going away: the page loses what was left, the store closes.
            }
        }
        if (_host is not null) await _host.DisposeAsync();
    }
}
