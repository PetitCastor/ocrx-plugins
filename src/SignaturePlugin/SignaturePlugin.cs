using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Ocrx.Contracts;
using Ocrx.Sdk;
using SignaturePluginRois = global::SignaturePlugin.Rois;

namespace SignaturePlugin;

public sealed class SignaturePlugin : IOcrxPlugin
{
    /// <summary>
    /// How far an observed signature may sit from a derived cluster total and still be that cluster,
    /// as an ABSOLUTE figure — not a fraction of the total, which is what it used to be.
    /// </summary>
    /// <remarks>
    /// A relative tolerance is exactly backwards for this table. The derived grid gets *denser* with
    /// cluster count (entries 15 apart become totals 90 apart at x6) while 2% of the total grows to
    /// ±500, so the readings least able to identify an ore were the ones judged most leniently: 18200
    /// was accepted as Bexalite x5 (200 off) when it was really a misread of Ice x4 at 17200.
    /// <para>
    /// 40 is slack for table drift against a game patch, not for OCR error: it is wide enough that
    /// every one of the 162 exact grid points in the shipped table (156 ore, 6 debris) still resolves
    /// to itself — the nearest ore total to any debris total is 100 away — and tight
    /// enough that the reported 18200 slip (200 off Bexalite x5) no longer resolves to anything.
    /// </para>
    /// <para>
    /// It is not, and cannot be, a defence against misreading in general. The derived grid is dense —
    /// Corundum x3 is 12675 and Quantanium x4 is 12680, five apart — so a slipped digit can land
    /// exactly on a neighbouring cluster with a delta of zero, and no tolerance distinguishes that from
    /// a correct reading. What this constant buys is that a slip has to be *lucky* to be believed
    /// instead of merely close; <see cref="SignatureConsensus"/> covers the separate case of a slip
    /// that does not repeat.
    /// </para>
    /// </remarks>
    internal const double MatchTolerance = 40;

    /// <summary>
    /// Reconnect attempts to ride out before a lost session is allowed to hide the overlay.
    /// </summary>
    /// <remarks>
    /// Attempts are paced by <c>PluginHostOptions.ReconnectDelay</c> (500 ms, no backoff), so this is
    /// roughly two seconds of genuine outage. A stream that drops and comes back on the first dial says
    /// nothing whatsoever about what is on screen, and clearing on it was one of the ways the overlay
    /// appeared and vanished in the same breath.
    /// </remarks>
    private const int ReconnectClearAttempt = 4;

    /// <summary>
    /// The opaque ids SignaturePlugin gives its projected settings — the overlay theme, position and size.
    /// The engine forwards each back untouched on a user edit and never learns what either means,
    /// which is exactly why they can live entirely inside this plugin with no engine-side manifest or
    /// version gate.
    /// </summary>
    private const string OverlayThemeSettingId = "overlayTheme";
    private const string PositionSettingId = "position";
    private const string ScaleSettingId = "overlayScale";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SignatureTable _table;
    private readonly SignatureAbsenceDebouncer _absence = new();
    private readonly SignatureConsensus _consensus = new();

    // The pristine base config and its path, held so a live theme switch can rebuild the overlay from
    // a clean base every time (see OnApplySettings). Null only in unit tests that exercise ticks
    // without wiring settings; production always supplies both through Program.cs.
    private readonly SignaturePluginConfig? _config;
    private readonly string? _configPath;
    private IPluginServices? _services;
    private string? _lastObservation;

    // The live ROI set: the calibrated counter zoomed for the current Star Citizen FOV, moved onto
    // the badge by the tracker when there is one, plus the tracker's search tiles. Swapped whole,
    // never mutated, because the host reads Rois on every connect. _pushedRois is the set the engine
    // is known to hold; whenever the two differ, the next tick pushes again.
    private IReadOnlyList<RoiSubscription> _rois = SignaturePluginRois.All;
    private IReadOnlyList<RoiSubscription>? _pushedRois;
    private bool _pushFailing;
    private readonly StarCitizenFovSource? _fov;

    // The calibrated counter as the current FOV zooms it: where the badge is assumed to be until the
    // tracker has seen it, and what size the tracked rect keeps.
    private RoiSubscription _zoomedCounter = SignaturePluginRois.Counter;

    // Set by a FOV change, cleared by the push that carries it. A tracker move does not set it: the
    // badge it follows is still there, and resetting the absence streaks on every move would keep
    // them from ever running out on a badge that has really gone.
    private bool _streakResetPending;
    private BadgeTracker? _tracker;

    // What tracking costs, summarised under --verbose every few seconds. The clock is injectable for tests.
    private TrackingStats? _stats;
    private Func<TimeSpan>? _clock;
    private static readonly long ClockOrigin = Stopwatch.GetTimestamp();

    public SignaturePlugin(SignatureTable? table = null) => _table = table ?? SignatureTable.LoadEmbedded();

    internal SignaturePlugin(SignatureTable? table, SignaturePluginConfig config, string configPath)
    {
        _table = table ?? SignatureTable.LoadEmbedded();
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _configPath = !string.IsNullOrWhiteSpace(configPath)
            ? configPath
            : throw new ArgumentException("Config path is required.", nameof(configPath));
    }
    public string Name => "SignaturePlugin";
    public IReadOnlyList<RoiSubscription> Rois => Volatile.Read(ref _rois);

    /// <summary>
    /// Where Star Citizen's FOV comes from. Null (unit tests) keeps the calibrated rect. Nothing is
    /// read until a session opens: only then does the plugin know whether the engine is replaying
    /// recorded frames, which must keep the calibrated rect whatever the live game is set to.
    /// </summary>
    internal StarCitizenFovSource? FovSource { get => _fov; init => _fov = value; }

    /// <summary>
    /// Follows the badge across the screen with the counter ROI itself: a Detailed ROI whose every read says where
    /// the number is, moved only when the number is about to leave it, and — while a number that was being read has
    /// gone — one search tile now and then (see <see cref="BadgeTracker"/>). Null (unit tests) keeps the counter where
    /// the FOV puts it. Like the FOV, tracking is off while the engine replays recorded frames: replay parity is
    /// measured at the calibrated rect.
    /// </summary>
    internal BadgeTracker? Tracker { get => _tracker; init => _tracker = value; }

    /// <summary>Monotonic time for the per-window performance summary; tests supply their own.</summary>
    internal Func<TimeSpan> Clock { get => _clock ??= () => Stopwatch.GetElapsedTime(ClockOrigin); init => _clock = value; }

    private TrackingStats Stats => _stats ??= new TrackingStats(Clock);

    /// <summary>
    /// The counter's text for this tick. With tracking on it is what <see cref="CounterReader"/> made of the
    /// Detailed result: the read itself when it is only the number (byte for byte what a Text ROI read), else the
    /// number word alone — a counter widened to follow the badge takes in the pin icon and a distance line — and
    /// nothing at all when no word is a credible signature or the rect's edge cut the number. Replay, and a
    /// plugin without a tracker, read the text as before.
    /// </summary>
    private bool TryReadCounter(TickContext ctx, out string text, out CounterReading? reading)
    {
        var id = Counter.Id;
        reading = null;
        if (_tracker is { LastReading: { }, LastCounterRead: not null } tracker && !ctx.Services.Engine.ReplayMode)
        {
            reading = tracker.LastReading;
            text = reading.Text;
            return true;
        }

        return ctx.Tick.TryGetText(id, out text);
    }

    /// <summary>
    /// Takes the tick's reading: observed as usual, unless it is a fragment or not a signature at all.
    /// A fragment (the rect's edge sliced the number: "7,140" for "17,140") is evidence the badge is still there
    /// but must never become an observation or feed the consensus, so it counts as presence, like a number that
    /// matches no cluster — it resets the blank run, so it cannot confirm an absence, while the stale-tick
    /// backstop still bounds how long it can hold the overlay. Text that is not a signature (the distance line
    /// "15.9km" in a rect widened to follow the badge) says nothing about the number: it counts as blank.
    /// </summary>
    private void Observe(TickContext ctx, string text, CounterReading? reading, TriggerKind trigger, bool force)
    {
        if (reading is { IsCut: true })
        {
            _services = ctx.Services;
            ctx.Services.LogVerbose($"signature tick: raw='{reading.Raw}' — cut by the counter's {(reading.Cut == CounterCut.Left ? "left" : "right")} edge, not read");
            ObserveAbsence(ctx, SignatureReading.Unmatched);
            return;
        }

        if (reading is { Text.Length: 0, Raw.Length: > 0 })
        {
            _services = ctx.Services;
            ctx.Services.LogVerbose($"signature tick: raw='{reading.Raw}' — no signature in it (ignored)");
            ObserveAbsence(ctx, SignatureReading.Blank);
            return;
        }

        EmitObservation(ctx, text, trigger, force);
    }

    private RoiSubscription Counter => Rois[0];

    public async Task OnTickAsync(TickContext ctx, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var scannedIn = _tracker?.State ?? TrackingState.Idle;

        await FollowAsync(ctx.Services, ctx.Tick, ct);
        if (TryReadCounter(ctx, out var text, out var reading))
            Observe(ctx, text, reading, TriggerKind.Auto, false);

        RecordTick(ctx, scannedIn, started);
    }

    /// <summary>Feeds the performance summary: the OCR area this tick carried (the counter, and a search tile
    /// when there was one) and how long this handler took.</summary>
    private void RecordTick(TickContext ctx, TrackingState scannedIn, long started)
    {
        // The tracker already holds this tick's results when it ran on it; replay reads them again.
        OcrRegionResult? counter, searched;
        if (_tracker is not null && !ctx.Services.Engine.ReplayMode)
            (counter, searched) = (_tracker.LastCounterRead, _tracker.LastTileRead);
        else
        {
            ctx.Tick.TryGetOcr(Counter.Id, out counter);
            ctx.Tick.TryGetOcr(BadgeTracker.TileId, out searched);
        }

        double area = 0;
        var tile = false;
        if (counter is not null)
            area += counter.CropWidth * counter.CropHeight;
        if (searched is not null)
        {
            area += searched.CropWidth * searched.CropHeight;
            tile = true;
        }

        Stats.Tick(scannedIn, area, tile, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (Stats.TakeSummary() is { } line)
            ctx.Services.LogVerbose(line);
    }

    public async Task OnManualTickAsync(TickContext ctx, CancellationToken ct)
    {
        // The rect this tick's text was read through, before a FOV change or the tracker moves it.
        // With tracking it can still be a tick or so behind the rect actually read, which moves
        // ~10 px a tick: the full frame beside it is what shows where the badge really was.
        var counter = Counter;
        await FollowAsync(ctx.Services, ctx.Tick, ct);
        if (!TryReadCounter(ctx, out var text, out var reading)) return;
        Observe(ctx, text, reading, TriggerKind.Manual, true);
        try
        {
            // Both are null unless saveDebugFrames is on. The whole frame — about 4 MB a press at 2560x1440 —
            // only on its own opt-in (dumpFullFrameOnManual): the counter crop is what calibration needs.
            // It goes first when asked for: it shows where the badge really was, which the crop (the rect the
            // text was read through, up to a tick behind) cannot.
            if (_config?.DumpFullFrameOnManual == true)
            {
                var frame = await ctx.Services.DumpFrameAsync(null, "signature-frame", ct);
                if (frame is not null) ctx.Services.LogVerbose($"signature read '{text.Trim()}' — full frame dumped to {frame}");
            }

            var png = await ctx.Services.DumpFrameAsync(counter.Rect, "counter", ct);
            if (png is not null) ctx.Services.LogVerbose($"signature read '{text.Trim()}' — frame dumped to {png}");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Dumping is a calibration aid, not a reason to discard the manual observation.
            ctx.Services.LogVerbose($"signature read '{text.Trim()}' — frame dump failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Keeps the ROI set right and pushes it whenever the engine is not known to hold it: moves the
    /// counter when the user changed Star Citizen's FOV since the last check, feeds the tick's OCR search
    /// tiles to the tracker (<paramref name="tick"/> is null at connect, when there are none yet), and
    /// pushes <see cref="Rois"/>. Runs on the tick loop (and at connect), so it never races itself;
    /// <see cref="Rois"/> is swapped before the engine is told, so a reconnect in between still
    /// subscribes the moved set. A failed push is retried on the next tick instead of being forgotten
    /// until the next change. Replay leaves the calibrated rect alone: recorded frames were captured
    /// at whatever FOV and badge position they were captured at.
    /// </summary>
    private async Task FollowAsync(IPluginServices services, TickData? tick, CancellationToken ct)
    {
        if ((_fov is null && _tracker is null) || services.Engine.ReplayMode)
            return;

        if (_fov is not null && _fov.Poll())
        {
            var factor = StarCitizenFovZoom.Factor(_fov.Current);
            var counter = ZoomedCounter(_fov.Current);
            if (counter != _zoomedCounter)
            {
                _zoomedCounter = counter;
                _tracker?.Zoom(counter, factor);
                _streakResetPending = true;
                services.Log(string.Create(CultureInfo.InvariantCulture,
                    $"Star Citizen FOV {_fov.Current:0.####}° (vertical) — counter ROI now ({counter.Rect.X},{counter.Rect.Y}) {counter.Rect.Width}x{counter.Rect.Height}, scale {counter.Scale:0.##}"));
            }
        }

        if (_tracker is { } tracker)
        {
            var engine = services.Engine;
            tracker.Frame(tick?.FrameWidth ?? engine.FrameWidth, tick?.FrameHeight ?? engine.FrameHeight, engine.ScanInterval);
            if (tick is not null)
                tracker.Observe(tick, services);
        }

        var next = _tracker?.CurrentSet() ?? [_zoomedCounter];
        if (!next.SequenceEqual(Rois))
            Volatile.Write(ref _rois, next);

        var pending = Rois;
        if (ReferenceEquals(pending, _pushedRois))
            return;

        try
        {
            await services.UpdateRoisAsync(pending, ct);
            _pushedRois = pending;
            _pushFailing = false;
            Stats.Push();
            // Blank reads through the old rect were a mis-aimed crop, not evidence the badge left.
            if (_streakResetPending)
            {
                _absence.ResetStreaks();
                _streakResetPending = false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Said once per failing stretch; each retry would otherwise log every tick.
            if (!_pushFailing) services.Log($"SignaturePlugin: counter ROI update failed, retrying: {ex.Message}");
            _pushFailing = true;
        }
    }

    private static RoiSubscription ZoomedCounter(double? verticalFov)
        => StarCitizenFovZoom.Apply(SignaturePluginRois.Counter, StarCitizenFovZoom.Factor(verticalFov));

    /// <summary>
    /// Projects the overlay-theme setting the moment a Track session opens, so the engine's panel has
    /// the current value before the first tick. A plugin built without a config (unit tests) has no
    /// setting to project and stays silent. Then reads Star Citizen's FOV, so the counter rect is
    /// zoomed right before the first tick of a live session. Tracking starts idle, which is the counter
    /// alone: nothing about it is pushed until a number has been read.
    /// </summary>
    public async Task OnConnectedAsync(IPluginServices services, CancellationToken ct)
    {
        // The host subscribed Rois as it stood when this session opened.
        _pushedRois = Rois;
        if (_config is not null)
            await services.PublishSettingsAsync(BuildSpec(_config), ct);
        await FollowAsync(services, null, ct);
    }

    /// <summary>
    /// Applies a user's theme, position and/or size edit entirely inside this process: validate each value
    /// against its own owner (<see cref="OverlayThemes"/>/<see cref="OverlayPositions"/>/<see cref="OverlayScales"/>), rebuild the
    /// live overlay from a clean base, republish the effective spec, and only then persist — so a
    /// failed rebuild leaves neither the running overlay nor config.json ahead of the other. The
    /// engine is never asked to validate anything.
    /// </summary>
    public async Task OnApplySettings(ApplySettings apply, IPluginServices services, CancellationToken ct)
    {
        if (_config is null || _configPath is null) return;

        var themeEdit = apply.Values.FirstOrDefault(value =>
            string.Equals(value.Id, OverlayThemeSettingId, StringComparison.Ordinal));
        var positionEdit = apply.Values.FirstOrDefault(value =>
            string.Equals(value.Id, PositionSettingId, StringComparison.Ordinal));
        var scaleEdit = apply.Values.FirstOrDefault(value =>
            string.Equals(value.Id, ScaleSettingId, StringComparison.Ordinal));
        if (themeEdit is null && positionEdit is null && scaleEdit is null)
            // None of the ids is one this plugin owns — the engine forwarded an edit that is not ours.
            // Nothing to do; never happens in practice but a no-op is the correct answer.
            return;

        // A blank value is a malformed edit, not a pick from the SELECT: reject it rather than let
        // Normalize silently read it as an intentional reset to the default. Every real choice the
        // engine forwards is one of the option strings this plugin declared. A rejected edit aborts
        // the whole apply rather than falling back to the other field alone — the id is ours but the
        // value is the user's, and the plugin, not the engine, is what rejected it.
        var theme = OverlayThemes.Normalize(_config.OverlayTheme);
        if (themeEdit is not null)
        {
            if (string.IsNullOrWhiteSpace(themeEdit.Value) || !OverlayThemes.IsKnown(OverlayThemes.Normalize(themeEdit.Value)))
            {
                services.Log($"SignaturePlugin: ignoring unknown overlay theme '{themeEdit.Value}'.");
                return;
            }
            theme = OverlayThemes.Normalize(themeEdit.Value);
        }

        var position = OverlayPositions.Normalize(_config.Position);
        if (positionEdit is not null)
        {
            if (string.IsNullOrWhiteSpace(positionEdit.Value) || !OverlayPositions.IsKnown(OverlayPositions.Normalize(positionEdit.Value)))
            {
                services.Log($"SignaturePlugin: ignoring unknown overlay position '{positionEdit.Value}'.");
                return;
            }
            position = OverlayPositions.Normalize(positionEdit.Value);
        }

        var scale = OverlayScales.Normalize(_config.OverlayScale);
        if (scaleEdit is not null)
        {
            if (!OverlayScales.TryParse(scaleEdit.Value, out scale))
            {
                services.Log($"SignaturePlugin: ignoring unknown overlay size '{scaleEdit.Value}'.");
                return;
            }
        }

        var themeChanged = !string.Equals(theme, OverlayThemes.Normalize(_config.OverlayTheme), StringComparison.Ordinal);
        var positionChanged = !string.Equals(position, OverlayPositions.Normalize(_config.Position), StringComparison.Ordinal);
        var scaleChanged = scale != OverlayScales.Normalize(_config.OverlayScale);
        if (!themeChanged && !positionChanged && !scaleChanged)
        {
            // Nothing actually changed — a same-value re-apply. Republish so the panel reflects the
            // current value, but do not rebuild — tearing down and re-drawing the overlay for a no-op
            // change would flicker it.
            await services.PublishSettingsAsync(BuildSpec(_config), ct);
            return;
        }

        // Apply both settings on a throwaway clone taken from the pristine base. _config's own Outputs
        // stay the shipped default preset, so the next apply — including one that only touches the
        // other field — always rebuilds from a clean overlay rather than from the last apply's mutated
        // dimensions.
        var edited = _config.CloneForSettings<SignaturePluginConfig>(_configPath);
        edited.OverlayTheme = theme;
        edited.Position = position;
        edited.OverlayScale = scale;
        OverlayThemes.Apply(edited);
        OverlayScales.Apply(edited);
        OverlayPositions.Apply(edited);

        // Rebuild and republish against the edited clone *before* committing anything to _config, so a
        // failure in either call leaves _config's in-memory values and the on-disk file agreeing on the
        // previous ones rather than half-advanced. The one state this cannot hold is the live overlay:
        // RebuildOutputsAsync swaps the running sinks first, so if PublishSettingsAsync then throws the
        // overlay shows the new values while config and the panel still read the old ones. That heals
        // on the next apply — _config is still the old values, so a change branch fires again — and
        // undoing it would mean a rollback inside the host's rebuild, which is not worth it for a
        // window this narrow.
        await services.RebuildOutputsAsync(edited, ct);

        // The rebuild just swapped in a fresh, not-yet-shown overlay window. Auto ticks only emit on a
        // changed reading (see EmitObservation's dedupe against _lastObservation), so without this the
        // new window would stay blank until the on-screen signature actually changed — the overlay
        // would look like it vanished for as long as the same ore sat on screen. Clearing the cache
        // forces the very next tick's reading through even if it is identical to the last one shown.
        _lastObservation = null;

        await services.PublishSettingsAsync(BuildSpec(edited), ct);

        _config.OverlayTheme = theme;
        _config.Position = position;
        _config.OverlayScale = scale;
        _config.Save(_configPath);
    }

    /// <summary>
    /// Builds the effective spec: two SELECT fields whose options come straight from
    /// <see cref="OverlayThemes.Options"/>/<see cref="OverlayPositions.Options"/> so they cannot drift
    /// from what can actually be applied, and whose values are the config's current theme and position
    /// in canonical form, plus the size as an INT bounded by <see cref="OverlayScales"/> (which the
    /// engine draws as a slider).
    /// </summary>
    private static SettingsSpec BuildSpec(SignaturePluginConfig config) =>
        new([
            new SettingsField(
                Id: OverlayThemeSettingId,
                Label: "Theme",
                Type: SettingsFieldType.Select,
                Value: OverlayThemes.Normalize(config.OverlayTheme),
                Options: OverlayThemes.Options,
                Group: "Overlay"),
            new SettingsField(
                Id: PositionSettingId,
                Label: "Position",
                Type: SettingsFieldType.Select,
                Value: OverlayPositions.Normalize(config.Position),
                Options: OverlayPositions.Options,
                Group: "Overlay"),
            new SettingsField(
                Id: ScaleSettingId,
                Label: "Size (%)",
                Type: SettingsFieldType.Int,
                Value: OverlayScales.Normalize(config.OverlayScale).ToString(CultureInfo.InvariantCulture),
                Min: OverlayScales.Min,
                Max: OverlayScales.Max,
                Group: "Overlay"),
        ]);

    public void OnSessionEvent(SessionEvent evt)
    {
        // Force the first post-gap observation through, but keep the active-state flag until an
        // invalid reading can clear it. Otherwise an object that disappeared during the dropped
        // frames would remain stale in configured sinks forever. The missed frames themselves are not
        // evidence the badge vanished, so they must not count toward the absence debounce either.
        //
        // The consensus deliberately survives the gap: its accepted value is still the best estimate
        // of what is on screen, and re-arming it would let the first post-gap read — as likely to be a
        // misread as any other — swap the named ore with no confirmation at all.
        if (evt is SessionEvent.TicksDropped)
        {
            _lastObservation = null;
            _absence.ResetStreaks();
        }

        // The session dropped, so the on-screen value is no longer being confirmed by anything —
        // lingerMs is 0, so nothing else will hide a stale reading. Held until the outage looks real
        // (see ReconnectClearAttempt); _lastObservation is only ever non-null once a tick has set
        // _services, so the null-conditional below is belt-and-suspenders.
        if (evt is SessionEvent.Reconnecting reconnecting
            && reconnecting.Attempt >= ReconnectClearAttempt
            && _lastObservation is not null)
        {
            _services?.EmitCleared(DateTime.UtcNow, Name);
            _lastObservation = null;

            // This clear bypasses the confirm-tick gate, so the debouncer must be told directly —
            // otherwise it still believes something is visible, and a partial away-streak from before
            // the disconnect would survive to fire a second, redundant clear a few ticks later.
            _absence.MarkCleared();
            _consensus.Reset();
        }
    }

    public IEnumerable<string> SummaryLines() => [$"  last signature: {_lastObservation ?? "none"}"];

    private void EmitObservation(TickContext ctx, string text, TriggerKind trigger, bool force)
    {
        _services = ctx.Services;
        var raw = text.Trim();

        if (!SignatureParser.TryParse(raw, out var read))
        {
            // A blank is deliberately neutral for the consensus: it says nothing about the value, only
            // about the crop. Breaking a challenger's run on one was tried and reverted — captured live
            // runs read blank on roughly four ticks in ten even with the badge plainly on screen, so
            // treating that as a signal just made every genuine rock change slower to adopt.
            ctx.Services.LogVerbose($"signature tick: raw='{raw}' — blank (no number parsed)");
            ObserveAbsence(ctx, SignatureReading.Blank);
            return;
        }

        // Consensus first, matching second: the number is the atomic OCR fact and the ore name is a
        // derived interpretation of it, so a slipped digit has to be caught before the table gets a
        // chance to turn it into a confident, plausible, wrong answer.
        var signature = _consensus.Observe(read);

        if (!_table.TryMatch(signature, MatchTolerance, out var match))
        {
            // Digits in the crop are proof the badge is still drawn — only a blank crop is evidence it
            // left. Conflating the two is what used to hide the overlay mid-scan: any reading that
            // resolved to no cluster counted toward the disappearance.
            LogReading(ctx, raw, read, signature, null);

            // Nothing is displaying this value, so there is nothing here worth defending. The consensus
            // exists to stop a slip from replacing a GOOD reading; an accepted value that resolves to
            // no cluster is not one, and holding it actively blocks recovery — a captured live run had
            // a truncated 21 accepted, and because the same misread recurred every other tick it kept
            // re-asserting itself and resetting the true reading's confirmation streak, pinning the
            // overlay on a stale ore for sixteen seconds. Standing down here means the next reading
            // that actually resolves is shown at once.
            _consensus.Reset();
            ObserveAbsence(ctx, SignatureReading.Unmatched);
            return;
        }

        LogReading(ctx, raw, read, signature, match);
        _absence.Observe(SignatureReading.Matched); // a match never confirms an absence

        var observation = JsonSerializer.Serialize(
            new SignatureEvent(match.Name, match.Kind, signature, match.Count, match.Delta, match.AlternateName, match.AlternateCount),
            JsonOptions);
        if (!force && observation == _lastObservation) return;

        // Fields carry the same match as named strings so an overlay template can interpolate
        // {cluster} instead of falling back to RawText, which is the whole JSON blob. Formatted
        // invariant: these are display and column values, not a locale-sensitive presentation.
        //
        // name/count remain the primary candidate alone, so existing consumers keep working — but a
        // template built from those two cannot express a tie, and rendering only the winner of one
        // would be a confident wrong answer. {cluster} is the placeholder that says what is actually
        // known, which is why the shipped template uses it.
        ctx.Services.Emit(new CaptureRecord(ctx.Tick.Timestamp, Name, trigger, observation)
        {
            Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["name"] = match.Name,
                ["kind"] = match.Kind,
                ["signature"] = signature.ToString(CultureInfo.InvariantCulture),
                ["count"] = match.Count.ToString(CultureInfo.InvariantCulture),
                ["delta"] = match.Delta.ToString(CultureInfo.InvariantCulture),
                ["cluster"] = match.Cluster,
                ["alternate"] = match.Alternate,
            },
        });
        _lastObservation = observation;
    }

    private void ObserveAbsence(TickContext ctx, SignatureReading reading)
    {
        if (!_absence.Observe(reading)) return;

        ctx.Services.EmitCleared(ctx.Tick.Timestamp, Name);
        _lastObservation = null;
        _consensus.Reset();
    }

    /// <summary>
    /// One line per tick under <c>--verbose</c>, tracing the whole chain the overlay depends on: what
    /// OCR returned, what parsed out of it, what the consensus is actually acting on, and what the
    /// table made of that.
    /// </summary>
    /// <remarks>
    /// Deliberately every tick rather than on change. The failures worth diagnosing here — a digit that
    /// flickers between two values, a crop that intermittently reads blank — are invisible in a log
    /// that only records the ticks where something happened, because their whole signature is *how
    /// often* an unchanged reading was reported as something else.
    /// </remarks>
    private static void LogReading(TickContext ctx, string raw, double read, double signature, SignatureMatch? match)
    {
        // "held" appears exactly on the ticks the consensus is refusing an unconfirmed change, which
        // is the single most useful thing in this log: a run of them is a digit flickering.
        var held = signature != read ? $" held={signature.ToString(CultureInfo.InvariantCulture)}" : "";
        var verdict = match is { } m
            ? $"{m.Cluster} (delta {m.Delta.ToString(CultureInfo.InvariantCulture)})"
            : $"no cluster within {MatchTolerance.ToString(CultureInfo.InvariantCulture)}";

        ctx.Services.LogVerbose(
            $"signature tick: raw='{raw}' read={read.ToString(CultureInfo.InvariantCulture)}{held} — {verdict}");
    }

    /// <param name="Alternate">The equally good runner-up ore when the total is ambiguous, else null.
    /// Nullable rather than an empty string so a consumer can test for it without knowing the display
    /// convention.</param>
    private sealed record SignatureEvent(
        string Name, string Kind, double Signature, int Count, double Delta,
        string? Alternate, int AlternateCount);
}
