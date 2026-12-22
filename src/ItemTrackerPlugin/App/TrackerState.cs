using System.Globalization;
using ItemTrackerPlugin.Data;
using ItemTrackerPlugin.Naming;
using ItemTrackerPlugin.Reconcile;
using ItemTrackerPlugin.Resolve;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace ItemTrackerPlugin.App;

/// <summary>What the UI shows for one item: its placement plus its human-readable name.</summary>
public sealed record NamedHolding(ItemHolding Holding, ResolvedName Name)
{
    public string Display => Name.Display;

    /// <summary>
    /// Where the item is, with any box or item on the way named as the item column names it.
    /// Defaults to the resolver's raw-class text for holdings built without a catalogue.
    /// </summary>
    public string Where { get; init; } = Holding.Where;
    public string ClassName => Holding.ItemClass;
    public ItemCategory Category => ItemCategories.Of(Name.Item?.TypeLabel, Holding.ItemClass);
}

/// <summary>
/// The current view of the world, shared by every connected page. Rebuilt after each
/// ingest pass; pages subscribe to <see cref="Changed"/> so tailing the live log updates
/// an open browser without a refresh.
/// </summary>
/// <param name="log">Optional so tests can build one bare; the host always supplies it.</param>
public sealed class TrackerState(
    TrackerDb db, WikiNameService names, TrackerOptions options, ILogger<TrackerState>? log = null)
{
    private readonly Lock _gate = new();

    /// <summary>
    /// One rebuild at a time. Rebuild is called from the ingest pass, the wiki refreshes and
    /// the page's Settings tab, and each reads the store then publishes what it read. Two at once
    /// let the one that read first publish last, replacing a snapshot that had the newest
    /// moves with one that did not — and nothing rebuilds again until something else moves.
    /// Run in turn, the last to publish is always the last to read.
    /// </summary>
    private readonly Lock _rebuildGate = new();

    private Snapshot _current = Snapshot.Empty;

    public event Action? Changed;

    public sealed record Snapshot(
        IReadOnlyList<NamedHolding> Holdings,
        HoldingResolver? Resolver,
        DateTimeOffset BuiltAt,
        IngestHealth Health,
        Reconciliation? Reconciliation = null)
    {
        public static readonly Snapshot Empty = new([], null, DateTimeOffset.MinValue, IngestHealth.Empty);
    }

    /// <summary>The game text ledger classes are named by, re-read only when its file changes.</summary>
    private (string Path, DateTime Written, GameLocalization Text)? _text;

    public Snapshot Current
    {
        get { lock (_gate) return _current; }
    }

    public WikiNameService Names => names;

    /// <summary>Re-reads the store and re-resolves every item, then notifies subscribers.</summary>
    public void Rebuild() => Rebuild(afterOptionsCaptured: null, afterResolverLoaded: null, beforePublish: null);

    internal void Rebuild(
        Action? afterOptionsCaptured, Action? afterResolverLoaded, Action? beforePublish,
        Action? afterLogDirCaptured = null)
    {
        lock (_rebuildGate)
        {
            // Keep the diagnostic values tied to this rebuild even if settings are changed
            // while the database snapshot and in-memory replay are being built.
            var (logDir, inceptionDate) = options.CaptureLogSource(afterLogDirCaptured);
            afterOptionsCaptured?.Invoke();

            IngestHealth? health = null;
            var resolver = HoldingResolver.Load(
                db,
                asOf: null,
                afterMovesRead: null,
                readAdditionalSnapshot: cn => health = LoadHealthSnapshot(cn, logDir, inceptionDate));
            afterResolverLoaded?.Invoke();
            var resolved = resolver.ResolveAll();
            var gameText = GameNamer(logDir);
            var holdings = resolved
                .Select(h => new NamedHolding(h, NameOf(h.ItemClass, gameText))
                {
                    Where = h.WhereNamed(c => NameOf(c, gameText).Display),
                })
                .ToList();

            var reconciliation = Reconcile(logDir, resolver, resolved);
            var snapshot = new Snapshot(holdings, resolver, DateTimeOffset.UtcNow, health!, reconciliation);
            beforePublish?.Invoke();

            lock (_gate)
            {
                _current = snapshot;
            }
        }

        // Outside the gate: subscribers only queue a re-render, and read Current when it runs.
        // One at a time, each shielded: the snapshot is already published, so a page that
        // throws must neither cost the pages after it their update nor fail the caller — an
        // ingest pass would record a failure, keep the rebuild owed and run another.
        foreach (var handler in Changed?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action)handler)();
            }
            catch (Exception ex)
            {
                log?.LogWarning(ex, "A snapshot subscriber failed");
            }
        }
    }

    /// <summary>
    /// The states, or none when they cannot be worked out: the ledger worked before the screen was
    /// read and must still publish when reconciling fails.
    /// </summary>
    private Reconciliation Reconcile(string logDir, HoldingResolver resolver, IReadOnlyList<ItemHolding> holdings)
    {
        try
        {
            return new Reconciler(Namer(logDir)).Run(ReconcileSources.Load(db, resolver, holdings));
        }
        catch (Exception ex) when (ex is SqliteException or IOException or FormatException or UnauthorizedAccessException)
        {
            log?.LogWarning(ex, "Reconciling with the screen failed; publishing the ledger alone");
            return Reconciliation.Empty;
        }
    }

    /// <summary>Names a class by the game's own text, else by the wiki when it knows the class.</summary>
    private ItemNamer Namer(string logDir) =>
        new(GameText(logDir), c => names.Resolve(c) is { Match: not NameMatch.None } n ? n.Display : null);

    /// <summary>
    /// The name an item is shown under. The wiki's comes first, but its catalogue lags the game: the
    /// newest variants of an armour are missing from it for weeks, while the game's own text has them
    /// from the day they ship. A wiki name reached by dropping a suffix is the base item's, so the
    /// game's name for the class goes before that too.
    /// </summary>
    private ResolvedName NameOf(string itemClass, ItemNamer gameText)
    {
        var wiki = names.Resolve(itemClass);
        return wiki.Match != NameMatch.Exact && gameText.Name(itemClass) is { } name && !IsPlaceholder(name)
            ? wiki with { Display = name, Match = NameMatch.GameText }
            : wiki;
    }

    /// <summary>Text for an item the game has not named yet: "Placeholder - CBD Boots", "[PH] ...".</summary>
    private static bool IsPlaceholder(string name) =>
        name.Contains("PLACEHOLDER", StringComparison.OrdinalIgnoreCase) || name.Contains("[PH]", StringComparison.OrdinalIgnoreCase);

    /// <summary>The game's text alone; none when it cannot be read, which must not cost the ledger.</summary>
    private ItemNamer GameNamer(string logDir)
    {
        try
        {
            return new ItemNamer(GameText(logDir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.LogWarning(ex, "Could not read the game's text; items are named by the wiki alone");
            return new ItemNamer(GameLocalization.Empty);
        }
    }

    /// <summary>
    /// The text of the install at <paramref name="logDir"/>. The game rewrites the file on patch day, with
    /// the names of the items the patch adds, and the tracker can be running through it.
    /// </summary>
    private GameLocalization GameText(string logDir)
    {
        var path = GameLocalization.PathFor(logDir);
        var written = File.GetLastWriteTimeUtc(path);
        if (_text is not { } cached || cached.Path != path || cached.Written != written)
            _text = cached = (path, written, GameLocalization.Load(logDir));
        return cached.Text;
    }

    private static IngestHealth LoadHealthSnapshot(
        SqliteConnection cn, string logDir, DateTimeOffset? inceptionDate)
    {
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            SELECT
                COUNT(*),
                SUM(CASE WHEN last_ts IS NOT NULL THEN 1 ELSE 0 END),
                COALESCE(SUM(unrecognised), 0),
                MAX(last_line_ts)
            FROM session
            """;

        using var r = cmd.ExecuteReader();
        r.Read();

        var logFiles = r.GetInt32(0);
        var filesWithLines = r.IsDBNull(1) ? 0 : Convert.ToInt32(r.GetValue(1), CultureInfo.InvariantCulture);
        var unrecognised = r.GetInt64(2);
        var newestLogLine = r.IsDBNull(3)
            ? (DateTimeOffset?)null
            : DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture);

        using var movesCmd = cn.CreateCommand();
        movesCmd.CommandText = "SELECT COUNT(*) FROM move";
        var moves = Convert.ToInt64(movesCmd.ExecuteScalar(), CultureInfo.InvariantCulture);

        // Each file keeps where the player stood at its watermark; the newest file's is the latest. A log
        // that has not placed the player yet falls back to the one before: in-game, the player spawns
        // where the last session ended far more often than not, and the page only opens on it.
        using var hereCmd = cn.CreateCommand();
        hereCmd.CommandText = """
            SELECT cur_loc_id FROM session
            WHERE cur_loc_id IS NOT NULL
            ORDER BY last_line_ts DESC, id DESC
            LIMIT 1
            """;
        var here = hereCmd.ExecuteScalar() as string;

        return new IngestHealth(
            logDir, inceptionDate, logFiles, filesWithLines, moves, unrecognised, newestLogLine)
        {
            CurrentLocationId = here,
        };
    }
}
