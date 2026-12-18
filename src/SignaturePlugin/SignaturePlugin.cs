using System.Globalization;
using System.Text.Json;
using Ocrx.Sdk;
using Ocrx.Sdk.Forms;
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
    private const double MatchTolerance = 40;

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
    /// The opaque ids SignaturePlugin gives its projected settings — the overlay's shape, font, colours,
    /// opacity, position and size, and the scan area. The engine forwards each back untouched on a user
    /// edit and never learns what any means, which is exactly why they can live entirely inside this
    /// plugin with no engine-side manifest or version gate.
    /// </summary>
    private const string ShapeSettingId = "overlayShape";
    private const string FontSettingId = "overlayFont";
    private const string ColorSettingId = "overlayColor";
    private const string OpacitySettingId = "overlayOpacity";
    private const string PositionSettingId = "position";
    private const string ScaleSettingId = "overlayScale";
    private const string RoiScaleSettingId = "roiScale";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SignatureTable _table;
    private readonly SignatureAbsenceDebouncer _absence = new();
    private readonly SignatureConsensus _consensus = new();

    // The pristine base config and its path, held so a live settings change can rebuild the overlay from
    // a clean base every time (see OnApplySettings). Null only in unit tests that exercise ticks
    // without wiring settings; production always supplies both through Program.cs.
    private readonly SignaturePluginConfig? _config;
    private readonly string? _configPath;
    private IPluginServices? _services;
    private string? _lastObservation;

    // The live counter set: the calibrated rect zoomed for the current Star Citizen FOV. Swapped
    // whole, never mutated, because the host reads Rois on every connect. _pushedRois is the set the
    // engine is known to hold; whenever the two differ, the next tick pushes again.
    private IReadOnlyList<RoiSubscription> _rois = SignaturePluginRois.All;
    private IReadOnlyList<RoiSubscription>? _pushedRois;
    private bool _pushFailing;
    private readonly StarCitizenFovSource? _fov;

    // The two things the live counter rect is derived from, besides the calibrated one: the last FOV
    // read (null until a live session reads one) and the user's ROI size percentage.
    private double? _fovDegrees;
    private int _roiScale = RoiScales.Default;

    // The settings page (OCRX 3.0.0 and later): the SDK's form, drawn from CurrentFields. The engine's
    // panel and the form both apply through ApplyAsync, one at a time under _applyGate. The page pump
    // hands messages over one at a time, and the form's edit callback has no services argument, so
    // OnPageMessage leaves them here for it.
    private readonly SettingsPage _settingsPage;
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private IPluginServices? _pageServices;
    private SettingsValues? _values;

    // The page applies on its own thread while the tick loop follows the FOV: the counter's inputs and
    // its swap are taken under _counterGate, never across an await, and pushes run one at a time.
    private readonly Lock _counterGate = new();
    private readonly SemaphoreSlim _pushGate = new(1, 1);

    // Set by an apply that rebuilt the overlay: the next matched reading is emitted even if unchanged,
    // so the fresh overlay window is not left blank. A flag the tick consumes, rather than clearing
    // _lastObservation from the applying thread, which the tick could overwrite straight after.
    private int _redrawPending;

    public SignaturePlugin(SignatureTable? table = null)
    {
        _table = table ?? SignatureTable.LoadEmbedded();
        _settingsPage = new SettingsPage(CurrentFields, OnFormEditAsync);
    }

    internal SignaturePlugin(SignatureTable? table, SignaturePluginConfig config, string configPath)
    {
        _table = table ?? SignatureTable.LoadEmbedded();
        _settingsPage = new SettingsPage(CurrentFields, OnFormEditAsync);
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _configPath = !string.IsNullOrWhiteSpace(configPath)
            ? configPath
            : throw new ArgumentException("Config path is required.", nameof(configPath));

        // The host subscribes Rois as it stands when the session opens, so the saved size must be in
        // it before then rather than waiting for the first push.
        _roiScale = RoiScales.Normalize(config.RoiScale);
        _values = SettingsValues.From(config);
        SetCounter(BuildCounter());
    }
    public string Name => "SignaturePlugin";

    /// <summary>
    /// The settings page, shown by OCRX 3.0.0 and later from the plugin's icon in the left bar
    /// (<c>view/index.html</c>, the SDK's settings form). An older engine ignores it and keeps showing
    /// the same settings in its own panel.
    /// </summary>
    public bool HasPage => true;
    public IReadOnlyList<RoiSubscription> Rois => Volatile.Read(ref _rois);

    /// <summary>
    /// Where Star Citizen's FOV comes from. Null (unit tests) keeps the calibrated rect. Nothing is
    /// read until a session opens: only then does the plugin know whether the engine is replaying
    /// recorded frames, which must keep the calibrated rect whatever the live game is set to.
    /// </summary>
    internal StarCitizenFovSource? FovSource { get => _fov; init => _fov = value; }

    private RoiSubscription Counter => Rois[0];

    public async Task OnTickAsync(TickContext ctx, CancellationToken ct)
    {
        await FollowFovAsync(ctx.Services, ct);
        if (ctx.Tick.TryGetText(Counter.Id, out var text))
            EmitObservation(ctx, text, TriggerKind.Auto, false);
    }

    public async Task OnManualTickAsync(TickContext ctx, CancellationToken ct)
    {
        // The rect this tick's text was read through, before a FOV change can move it.
        var counter = Counter;
        await FollowFovAsync(ctx.Services, ct);
        if (!ctx.Tick.TryGetText(counter.Id, out var text)) return;
        EmitObservation(ctx, text, TriggerKind.Manual, true);
        try
        {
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
    /// Moves the counter ROI when the user changed Star Citizen's FOV since the last check, and
    /// pushes <see cref="Rois"/> whenever the engine is not known to hold it. Runs on the tick loop
    /// (and at connect); a scan-area edit from the page or the panel changes the same counter from another
    /// thread, so the counter's inputs and its swap are taken under <c>_counterGate</c> and pushes run one
    /// at a time. <see cref="Rois"/> is swapped before the engine is told, so a reconnect in between still subscribes the moved rect. A failed push is retried on
    /// the next tick instead of being forgotten until the next FOV change. Replay leaves the
    /// calibrated rect alone: recorded frames were captured at whatever FOV they were captured at.
    /// </summary>
    private async Task FollowFovAsync(IPluginServices services, CancellationToken ct)
    {
        if (_fov is null || services.Engine.ReplayMode)
            return;

        if (_fov.Poll())
        {
            RoiSubscription counter;
            bool moved;
            lock (_counterGate)
            {
                _fovDegrees = _fov.Current;
                counter = BuildCounter();
                moved = counter != Counter;
                if (moved) SetCounter(counter);
            }
            if (moved)
            {
                services.Log(string.Create(CultureInfo.InvariantCulture,
                    $"Star Citizen FOV {_fov.Current:0.####}° (vertical) — counter ROI now ({counter.Rect.X},{counter.Rect.Y}) {counter.Rect.Width}x{counter.Rect.Height}, scale {counter.Scale:0.##}"));
            }
        }

        await PushPendingRoisAsync(services, ct);
    }

    /// <summary>Tells the engine about <see cref="Rois"/> when it is not known to hold them.</summary>
    private async Task PushPendingRoisAsync(IPluginServices services, CancellationToken ct)
    {
        await _pushGate.WaitAsync(ct);
        try
        {
            await PushPendingRoisLockedAsync(services, ct);
        }
        finally
        {
            _pushGate.Release();
        }
    }

    private async Task PushPendingRoisLockedAsync(IPluginServices services, CancellationToken ct)
    {
        var pending = Rois;
        if (ReferenceEquals(pending, _pushedRois))
            return;

        try
        {
            await services.UpdateRoisAsync(pending, ct);
            _pushedRois = pending;
            _pushFailing = false;
            // Blank reads through the old rect were a mis-aimed crop, not evidence the badge left.
            _absence.ResetStreaks();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Said once per failing stretch; each retry would otherwise log every tick.
            if (!_pushFailing) services.Log($"SignaturePlugin: counter ROI update failed, retrying: {ex.Message}");
            _pushFailing = true;
        }
    }

    /// <summary>The calibrated counter, zoomed for the last FOV read and then grown by the user's ROI size.
    /// Both leave the calibrated subscription untouched at their defaults.</summary>
    private RoiSubscription BuildCounter()
        => RoiScales.Apply(
            StarCitizenFovZoom.Apply(SignaturePluginRois.Counter, StarCitizenFovZoom.Factor(_fovDegrees)),
            _roiScale);

    /// <summary>Swaps the live set. The calibrated one keeps its shared <see cref="SignaturePluginRois.All"/>
    /// instance, so a plugin that never moves the rect still serves exactly what it always did.</summary>
    private void SetCounter(RoiSubscription counter)
        => Volatile.Write(ref _rois, ReferenceEquals(counter, SignaturePluginRois.Counter) ? SignaturePluginRois.All : [counter]);

    /// <summary>
    /// Publishes the settings the moment a Track session opens, both ways an engine may show them: the
    /// page's form (<see cref="SettingsPage"/>, OCRX 3.0.0 and later, kept as page state for a page that
    /// opens later) and the SettingsSpec projection, which an engine older than 3.0.0 draws in its
    /// Settings panel and which OCRX 3.0 still reads. A plugin built without a config (unit tests) has no
    /// setting to publish and stays silent. Then reads Star Citizen's FOV, so the counter rect is zoomed
    /// right before the first tick of a live session.
    /// </summary>
    public async Task OnConnectedAsync(IPluginServices services, CancellationToken ct)
    {
        // The host subscribed Rois as it stood when this session opened.
        _pushedRois = Rois;
        if (_config is not null)
        {
            await services.PublishSettingsAsync(BuildSpec(_config), ct);
            await PublishFormAsync(services, ct);
        }
        await FollowFovAsync(services, ct);
    }

    /// <summary>
    /// A message from the page: the settings form's own (an edit the user committed), handled by
    /// <see cref="SettingsPage"/>, which checks it against the fields last published and calls
    /// <see cref="OnFormEditAsync"/>. The page has nothing else to say, so anything else is dropped.
    /// </summary>
    public async Task OnPageMessage(string json, IPluginServices services, CancellationToken ct)
    {
        // The page pump hands messages over one at a time, so the edit callback below reads this.
        _pageServices = services;
        if (!await _settingsPage.HandleAsync(json, services, ct))
            services.Log("SignaturePlugin: ignoring a message from the page that is not a settings edit.");
    }

    /// <summary>
    /// The engine's Settings panel (an engine older than 3.0.0, or OCRX 3.0's own panel): applies an
    /// overlay or scan-area edit through <see cref="ApplyAsync"/>, then refreshes the
    /// page's form so an open page shows the same values. A value the plugin refuses is logged and
    /// changes nothing. The engine is never asked to validate anything.
    /// </summary>
    public async Task OnApplySettings(ApplySettings apply, IPluginServices services, CancellationToken ct)
    {
        if (_config is null || _configPath is null) return;

        string? Edit(string id) => apply.Values
            .FirstOrDefault(value => string.Equals(value.Id, id, StringComparison.Ordinal))?.Value;

        var edits = new SettingsEdits(
            Shape: Edit(ShapeSettingId), Font: Edit(FontSettingId), Color: Edit(ColorSettingId),
            Opacity: Edit(OpacitySettingId), Position: Edit(PositionSettingId), Scale: Edit(ScaleSettingId),
            RoiScale: Edit(RoiScaleSettingId));
        if (edits.IsEmpty)
            // None of the ids is one this plugin owns — the engine forwarded an edit that is not ours,
            // or the retired overlayTheme from a panel drawn before the update. Nothing to do.
            return;

        if (await ApplyAsync(edits, services, ct) is { } error)
        {
            services.Log($"SignaturePlugin: {error}");
            return;
        }
        await PublishFormAsync(services, ct);
    }

    /// <summary>
    /// One edit committed on the page's form. <see cref="SettingsPage"/> has already checked the field,
    /// the value's type, a select's options and a slider's range; <see cref="ApplyAsync"/> checks the
    /// rest exactly as for the panel. The answer refreshes the form from the values now in effect.
    /// </summary>
    private async Task<SettingsResult> OnFormEditAsync(SettingsEdit edit)
    {
        if (_config is null || _configPath is null || _pageServices is not { } services)
            return SettingsResult.Fail("SignaturePlugin has no settings to change in this run.");

        var text = edit.Value switch
        {
            string s => s,
            int i => i.ToString(CultureInfo.InvariantCulture),
            _ => null,
        };
        text ??= "";
        var edits = edit.FieldId switch
        {
            ShapeSettingId => new SettingsEdits(Shape: text),
            FontSettingId => new SettingsEdits(Font: text),
            ColorSettingId => new SettingsEdits(Color: text),
            OpacitySettingId => new SettingsEdits(Opacity: text),
            PositionSettingId => new SettingsEdits(Position: text),
            ScaleSettingId => new SettingsEdits(Scale: text),
            RoiScaleSettingId => new SettingsEdits(RoiScale: text),
            _ => SettingsEdits.None,
        };
        if (edits.IsEmpty) return SettingsResult.Fail("This setting no longer exists.");

        // Not the page message's token: a page closed mid-apply must not leave the overlay rebuilt while
        // config.json and the panel still hold the old values.
        if (await ApplyAsync(edits, services, CancellationToken.None) is { } error)
        {
            services.Log($"SignaturePlugin: {error}");
            return SettingsResult.Fail("SignaturePlugin cannot use this value.");
        }
        return SettingsResult.Refresh(CurrentFields());
    }

    /// <summary>
    /// Applies an overlay and/or scan-area edit entirely inside this process, whether it came from the
    /// engine's panel or the page's form: validate each value against its own owner (the
    /// <c>Overlay*</c> classes and <see cref="RoiScales"/>),
    /// rebuild the live overlay from a clean base, republish the effective spec, and only then persist —
    /// so a failed rebuild leaves neither the running overlay nor config.json ahead of the other. One
    /// apply at a time: the panel and the page reach this from different threads.
    /// </summary>
    /// <returns>Null when applied (or nothing changed); otherwise why the edit was refused, and nothing changed.</returns>
    private async Task<string?> ApplyAsync(SettingsEdits edits, IPluginServices services, CancellationToken ct)
    {
        await _applyGate.WaitAsync(ct);
        try
        {
            return await ApplyLockedAsync(edits, services, ct);
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private async Task<string?> ApplyLockedAsync(SettingsEdits edits, IPluginServices services, CancellationToken ct)
    {
        var config = _config!;
        var configPath = _configPath!;

        var current = SettingsValues.From(config);

        if (!TryPick(edits.Shape, current.Shape, OverlayShapes.Normalize, OverlayShapes.IsKnown, out var shape))
            return $"ignoring unknown overlay shape '{edits.Shape}'.";
        if (!TryPick(edits.Font, current.Font, OverlayFonts.Normalize, OverlayFonts.IsKnown, out var font))
            return $"ignoring unknown overlay font '{edits.Font}'.";
        if (!TryPick(edits.Color, current.Color, OverlayColors.Normalize, OverlayColors.IsKnown, out var color))
            return $"ignoring unknown overlay colour '{edits.Color}'.";
        if (!TryPick(edits.Position, current.Position, OverlayPositions.Normalize, OverlayPositions.IsKnown, out var position))
            return $"ignoring unknown overlay position '{edits.Position}'.";

        var opacity = current.Opacity;
        if (edits.Opacity is { } opacityEdit && !OverlayOpacities.TryParse(opacityEdit, out opacity))
            return $"ignoring unknown overlay opacity '{opacityEdit}'.";

        var scale = current.Scale;
        if (edits.Scale is { } scaleEdit && !OverlayScales.TryParse(scaleEdit, out scale))
            return $"ignoring unknown overlay size '{scaleEdit}'.";

        var roiScale = current.RoiScale;
        if (edits.RoiScale is { } roiScaleEdit && !RoiScales.TryParse(roiScaleEdit, out roiScale))
            return $"ignoring unknown scan area size '{roiScaleEdit}'.";

        var next = new SettingsValues(shape, font, color, opacity, position, scale, roiScale);
        if (next == current)
        {
            // Nothing actually changed — a same-value re-apply. Republish so the panel reflects the
            // current value, but do not rebuild — tearing down and re-drawing the overlay for a no-op
            // change would flicker it.
            await services.PublishSettingsAsync(BuildSpec(config), ct);
            return null;
        }

        // Every setting but the scan area restyles the overlay; the scan area only moves the crop.
        var overlayChanged = next with { RoiScale = current.RoiScale } != current;
        var roiScaleChanged = roiScale != current.RoiScale;

        // Apply every setting on a throwaway clone taken from the pristine base. _config's own Outputs
        // stay the shipped default preset, so the next apply — including one that only touches another
        // field — always rebuilds from a clean overlay rather than from the last apply's mutated
        // dimensions.
        var edited = config.CloneForSettings<SignaturePluginConfig>(configPath);
        Store(edited, next);
        OverlayStyle.Apply(edited);

        // Rebuild and republish against the edited clone *before* committing anything to _config, so a
        // failure in either call leaves _config's in-memory values and the on-disk file agreeing on the
        // previous ones rather than half-advanced. The one state this cannot hold is the live overlay:
        // RebuildOutputsAsync swaps the running sinks first, so if PublishSettingsAsync then throws the
        // overlay shows the new values while config and the panel still read the old ones. That heals
        // on the next apply — _config is still the old values, so a change branch fires again — and
        // undoing it would mean a rollback inside the host's rebuild, which is not worth it for a
        // window this narrow.
        if (overlayChanged)
        {
            await services.RebuildOutputsAsync(edited, ct);

            // The rebuild just swapped in a fresh, not-yet-shown overlay window. Auto ticks only emit on a
            // changed reading (see EmitObservation's dedupe against _lastObservation), so without this the
            // new window would stay blank until the on-screen signature actually changed — the overlay
            // would look like it vanished for as long as the same ore sat on screen. Clearing the cache
            // forces the very next tick's reading through even if it is identical to the last one shown.
            Volatile.Write(ref _redrawPending, 1);
        }

        await services.PublishSettingsAsync(BuildSpec(edited), ct);

        // The scan area only moves the engine's crop, never the overlay, so it is pushed on its own and
        // never rebuilds anything. A failed push is retried by the tick loop like a FOV change's.
        if (roiScaleChanged)
        {
            lock (_counterGate)
            {
                _roiScale = roiScale;
                SetCounter(BuildCounter());
            }
            await PushPendingRoisAsync(services, ct);
        }

        Store(config, next);
        config.Save(configPath);
        Volatile.Write(ref _values, SettingsValues.From(config));
        return null;
    }

    /// <summary>
    /// The value a select edit leaves in effect: <paramref name="current"/> when the setting was not
    /// edited, else the edit in canonical form. False for a blank or unknown value — a blank is a
    /// malformed edit, not a pick from the SELECT, and must not be read as a reset to the default.
    /// Every real choice the engine or the form forwards is one of the option strings this plugin
    /// declared, so a refused value aborts the whole apply rather than falling back to the others.
    /// </summary>
    private static bool TryPick(string? edit, string current, Func<string?, string> normalize,
        Func<string, bool> isKnown, out string value)
    {
        value = current;
        if (edit is null) return true;
        if (string.IsNullOrWhiteSpace(edit) || !isKnown(normalize(edit))) return false;
        value = normalize(edit);
        return true;
    }

    private static void Store(SignaturePluginConfig config, SettingsValues values)
    {
        config.OverlayShape = values.Shape;
        config.OverlayFont = values.Font;
        config.OverlayColor = values.Color;
        config.OverlayOpacity = values.Opacity;
        config.Position = values.Position;
        config.OverlayScale = values.Scale;
        config.RoiScale = values.RoiScale;
    }

    /// <summary>
    /// Sends the page's form the values now in effect. An engine older than 3.0.0 has no page: the SDK
    /// still writes the message on the session's stream (a <c>plugin_to_page</c> request), and such an
    /// engine's request loop has no case for it, so it is dropped unread (engine v2.3.0's
    /// <c>CaptureGrpcService</c>). A form that cannot be sent costs only the page's copy, so it is logged and the
    /// panel's edit stands.
    /// </summary>
    private async Task PublishFormAsync(IPluginServices services, CancellationToken ct)
    {
        try
        {
            await _settingsPage.PublishAsync(services, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            services.Log($"SignaturePlugin: could not send the settings to the page: {ex.Message}");
        }
    }

    /// <summary>
    /// The page's form: the same settings as <see cref="BuildSpec"/>, from the same option lists and
    /// bounds, in the same two groups. Size, opacity and scan area are sliders (an int field with both a
    /// min and a max) moving in whole percent, so every value a config may already hold is on the grid.
    /// </summary>
    internal IReadOnlyList<FormField> CurrentFields()
    {
        if (Volatile.Read(ref _values) is not { } values) return [];
        return
        [
            new GroupField("overlay", "Overlay",
            [
                new SelectField(ShapeSettingId, "Shape", values.Shape, Options(OverlayShapes.Options)),
                new SelectField(FontSettingId, "Font", values.Font, Options(OverlayFonts.Options)),
                new SelectField(ColorSettingId, "Colours", values.Color, Options(OverlayColors.Options)),
                new IntField(ScaleSettingId, "Size", values.Scale,
                    Min: OverlayScales.Min, Max: OverlayScales.Max, Unit: "%",
                    Description: "Shrinks the whole overlay, text included. Its position stays where it is."),
                new IntField(OpacitySettingId, "Opacity", values.Opacity,
                    Min: OverlayOpacities.Min, Max: OverlayOpacities.Max, Unit: "%",
                    Description: "How solid the background is. The text always stays fully visible."),
                new SelectField(PositionSettingId, "Position", values.Position, Options(OverlayPositions.Options)),
            ]),
            new GroupField("detection", "Detection",
            [
                new IntField(RoiScaleSettingId, "Scan area", values.RoiScale,
                    Min: RoiScales.Min, Max: RoiScales.Max, Unit: "%",
                    Description: "Enlarges the region read for the signature number. Raise it if the reading drops out while the badge is on screen."),
            ]),
        ];

        static IReadOnlyList<SelectOption> Options(IReadOnlyList<SettingsOption> options) =>
            [.. options.Select(option => new SelectOption(option.Value, option.Label))];
    }

    /// <summary>
    /// Builds the effective spec, in the page form's order: the SELECT fields take their options straight
    /// from each setting's own <c>Options</c> list so they cannot drift from what can actually be applied,
    /// and every value is the config's current one in canonical form; size, opacity and scan area are
    /// INTs bounded by their owners (which the engine draws as sliders).
    /// </summary>
    private static SettingsSpec BuildSpec(SignaturePluginConfig config)
    {
        var values = SettingsValues.From(config);
        return new([
            Select(ShapeSettingId, "Shape", values.Shape, OverlayShapes.Options, "Overlay"),
            Select(FontSettingId, "Font", values.Font, OverlayFonts.Options, "Overlay"),
            Select(ColorSettingId, "Colours", values.Color, OverlayColors.Options, "Overlay"),
            Percent(ScaleSettingId, "Size (%)", values.Scale, OverlayScales.Min, OverlayScales.Max, "Overlay"),
            Percent(OpacitySettingId, "Opacity (%)", values.Opacity, OverlayOpacities.Min, OverlayOpacities.Max, "Overlay"),
            Select(PositionSettingId, "Position", values.Position, OverlayPositions.Options, "Overlay"),
            Percent(RoiScaleSettingId, "Scan area (%)", values.RoiScale, RoiScales.Min, RoiScales.Max, "Detection"),
        ]);

        static SettingsField Select(string id, string label, string value, IReadOnlyList<SettingsOption> options, string group) =>
            new(Id: id, Label: label, Type: SettingsFieldType.Select, Value: value, Options: options, Group: group);

        static SettingsField Percent(string id, string label, int value, int min, int max, string group) =>
            new(Id: id, Label: label, Type: SettingsFieldType.Int,
                Value: value.ToString(CultureInfo.InvariantCulture), Min: min, Max: max, Group: group);
    }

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
        var redraw = Interlocked.Exchange(ref _redrawPending, 0) == 1;
        if (!force && !redraw && observation == _lastObservation) return;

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
