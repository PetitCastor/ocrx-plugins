using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.Model;
using ItemTrackerPlugin.Naming;
using ItemTrackerPlugin.Reconcile;
using ItemTrackerPlugin.Resolve;

namespace ItemTrackerPlugin.ViewData;

/// <summary>Every item the view shows, each as a JSON row under the place it is grouped by.</summary>
internal sealed class Rows
{
    private readonly HoldingResolver? _resolver;
    private readonly int _history;
    private readonly ILookup<string, MoveRecord> _movesByClass;
    private readonly Dictionary<ItemHolding, ReconciledHolding> _judged;

    /// <summary>Purchases by item class, read once per class however many rows it has.</summary>
    private readonly Dictionary<string, JsonObject?> _purchases = new(StringComparer.Ordinal);

    public Rows(TrackerState.Snapshot snapshot, Reconciliation reconciliation, HoldingResolver? resolver, int historyPerItem)
    {
        _resolver = resolver;
        _history = historyPerItem;
        _movesByClass = historyPerItem > 0 && resolver is not null
            ? resolver.Moves.ToLookup(m => m.ItemClass, StringComparer.OrdinalIgnoreCase)
            : Enumerable.Empty<MoveRecord>().ToLookup(m => m.ItemClass);
        _judged = new Dictionary<ItemHolding, ReconciledHolding>(ReferenceEqualityComparer.Instance);
        foreach (var held in reconciliation.Holdings) _judged[held.Holding] = held;

        var items = new List<Row>();
        foreach (var named in snapshot.Holdings)
        {
            if (Ledger(named) is { } row) items.Add(row);
        }

        items.AddRange(reconciliation.Arrivals.Select(Arrival));
        Items = items;
    }

    public IReadOnlyList<Row> Items { get; }

    private Row? Ledger(NamedHolding named)
    {
        var h = named.Holding;
        var (kind, id, label) = h switch
        {
            { IsAtStation: true } => (RowKind.Station, h.Root!.Key, ""),
            { IsInShip: true } => (RowKind.Ship, h.Root!.Key, ""),
            // A scope or a magazine on a dropped rifle is shown with the rifle, not as a drop of its own.
            { IsDropped: true } when _resolver?.IsPart(h) != true => (RowKind.Dropped, h.Root!.Key, h.Root.Label),
            // Of what lies on a body, only what was stored in the gear is lost: the worn gear, and
            // what hangs on it, comes back at the respawn (HoldingResolver.IsLostAtDeath).
            _ when _resolver?.IsLostAtDeath(h) == true => (RowKind.LostAtDeath, h.Root!.Key, ""),
            _ => (RowKind.Station, "", ""),
        };
        // Worn, carried and lost-track items, the parts of a dropped item and the worn gear on a body
        // are not listed: the tracker exists to find what was put away, or lost.
        if (id.Length == 0 && kind == RowKind.Station) return null;

        _judged.TryGetValue(h, out var judged);
        var state = judged?.State ?? PlacementState.Deduced;
        var json = new JsonObject
        {
            ["name"] = named.Display,
            ["itemClass"] = h.ItemClass,
            ["quantity"] = h.Quantity,
            ["state"] = ViewDocument.StateName(state),
            ["reason"] = judged?.Reason ?? "Not compared with the screen",
            ["seenAt"] = judged?.SeenAt is { } seen ? ViewDocument.Iso(seen) : null,
            ["lastMove"] = ViewDocument.Iso(h.LastMove),
            ["lastMoveType"] = h.LastMoveType,
            ["where"] = h.Where,
            ["caveats"] = new JsonArray(h.Caveats.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["history"] = History(h),
            ["category"] = ViewDocument.CategoryId(named.Category),
            ["bought"] = h.Origin == ItemOrigin.Bought,
            ["purchase"] = h.Origin == ItemOrigin.Bought ? Purchase(h.ItemClass) : null,
        };
        return new Row(kind, id, label, json, h);
    }

    private static Row Arrival(UnknownArrival a) => new(RowKind.Arrival, a.LocationId, "", new JsonObject
    {
        ["name"] = a.Name,
        ["itemClass"] = a.ItemClass,
        ["quantity"] = a.Quantity,
        ["state"] = ViewDocument.StateName(a.State),
        ["reason"] = a.Reason,
        ["seenAt"] = ViewDocument.Iso(a.SeenAt),
        ["lastMove"] = null,
        ["lastMoveType"] = "Seen on screen",
        ["where"] = "no log line places it here",
        ["caveats"] = new JsonArray(),
        ["history"] = new JsonArray(),
        ["category"] = ViewDocument.CategoryId(ItemCategories.Of(null, a.ItemClass)),
        ["bought"] = false,
        ["purchase"] = null,
    });

    /// <summary>
    /// The newest purchase of an item class, with how many there were in all; null when the logs
    /// hold none since the tracker last started over. A copy per row, since a JSON node has one parent.
    /// </summary>
    private JsonObject? Purchase(string itemClass)
    {
        if (!_purchases.TryGetValue(itemClass, out var purchase))
        {
            var bought = _resolver?.Purchases(itemClass) ?? [];
            purchase = bought.Count == 0 ? null : new JsonObject
            {
                ["at"] = ViewDocument.Iso(bought[0].At),
                ["shop"] = bought[0].Shop,
                ["quantity"] = bought[0].Quantity,
                // The log does not always give the price; a missing one is unknown, not free.
                ["price"] = bought[0].Price is { } price ? JsonValue.Create(price) : null,
                ["place"] = bought[0].PlaceLabel,
                ["count"] = bought.Count,
            };
            _purchases[itemClass] = purchase;
        }

        return (JsonObject?)purchase?.DeepClone();
    }

    /// <summary>The newest moves of the item, newest first: its own for a named one, else those of its kind at its place.</summary>
    private JsonArray History(ItemHolding h)
    {
        var moves = new JsonArray();
        if (_history == 0 || _resolver is null) return moves;

        IEnumerable<MoveRecord> source = h.Geid is { } geid
            ? _resolver.History(geid)
            : _movesByClass[h.ItemClass].Where(m => Touches(m, h.Root));

        foreach (var m in source.OrderByDescending(m => m.Timestamp).Take(_history))
        {
            moves.Add(new JsonObject
            {
                ["at"] = ViewDocument.Iso(m.Timestamp),
                ["type"] = m.ArrivedBy,
                ["from"] = Endpoint(m.SourceKind, m.SourceKey),
                ["to"] = Endpoint(m.TargetKind, m.TargetKey),
                ["amount"] = m.Units,
                ["result"] = m.Result,
            });
        }

        return moves;
    }

    private static bool Touches(MoveRecord m, HoldingLink? root) =>
        root is not null
        && ((m.SourceKind == root.Kind && m.SourceKey == root.Key) || (m.TargetKind == root.Kind && m.TargetKey == root.Key));

    private string Endpoint(InventoryKind kind, string key) => kind switch
    {
        InventoryKind.Location => _resolver!.PlaceLabel(key),
        InventoryKind.Container => "a container",
        InventoryKind.Equipped => "your character",
        InventoryKind.World => "the ground",
        InventoryKind.Ship => _resolver!.ShipLabel(key),
        _ => "elsewhere",
    };
}
