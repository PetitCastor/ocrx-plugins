using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.Ingest;
using ItemTrackerPlugin.Model;
using ItemTrackerPlugin.Naming;
using ItemTrackerPlugin.Reconcile;
using ItemTrackerPlugin.Resolve;

namespace ItemTrackerPlugin.ViewData;

/// <summary>
/// The one JSON document the read-only view renders: the ledger snapshot with each placement's state,
/// grouped the way the tabs show it (locations by system and station, ships one by one, drops by place,
/// losses by death), with the character resets and the game build the status line names.
/// Keys are camel-cased by hand, so the shape the page reads is visible here and nowhere else. Text is
/// plain data for the page to put in with <c>textContent</c>; nothing in it is markup.
/// </summary>
public static class ViewDocument
{
    public const int Schema = 2;

    /// <summary>Moves kept per item. The document goes to the window in-process, so nothing caps its size.</summary>
    public const int FullHistory = 8;

    /// <param name="snapshot">The ledger as last rebuilt.</param>
    /// <param name="historyPerItem">Moves kept per item.</param>
    /// <param name="describeBuild">
    /// What to call a game build; the version the RSI launcher's logs give it by default
    /// (<see cref="GameVersionCatalog.Describe"/>). Tests pass their own, so no launcher log is read.
    /// </param>
    public static JsonObject Build(
        TrackerState.Snapshot snapshot, int historyPerItem = FullHistory, Func<int, string>? describeBuild = null)
    {
        var describe = describeBuild ?? (build => GameVersionCatalog.Describe(build));
        var reconciliation = snapshot.Reconciliation ?? Reconciliation.Empty;
        var resolver = snapshot.Resolver;
        var rows = new Rows(snapshot, reconciliation, resolver, historyPerItem);

        // Screen-only arrivals at a station the ledger holds nothing at still belong on the list. The game
        // re-issues a station's id from time to time, so rows are grouped by the place every alias resolves
        // to, or one station would show up once per id it was ever given.
        var stations = rows.Items
            .Where(r => r.Kind is RowKind.Station or RowKind.Arrival)
            .GroupBy(r => PlaceIdOf(r.PlaceId, resolver))
            .Select(g => Station(g.Key, g.ToList(), reconciliation, resolver))
            .ToList();

        var systems = new JsonArray();
        foreach (var system in stations.GroupBy(s => s.System)
                     .OrderBy(g => g.Key == Place.UnknownSystem).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            systems.Add(new JsonObject
            {
                ["name"] = system.Key,
                ["stations"] = new JsonArray(system.Select(s => (JsonNode)s.Station)
                    .OrderBy(s => s["name"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase).ToArray()),
            });
        }

        return new JsonObject
        {
            ["schema"] = Schema,
            ["builtAt"] = Iso(snapshot.BuiltAt),
            ["counts"] = Tally(reconciliation.Count(PlacementState.Verified), reconciliation.Count(PlacementState.Deduced),
                reconciliation.Count(PlacementState.Stale), reconciliation.Count(PlacementState.Conflict)),
            ["ledger"] = new JsonObject
            {
                ["moves"] = snapshot.Health.Moves,
                ["logFiles"] = snapshot.Health.LogFiles,
                ["newestLogLine"] = snapshot.Health.NewestLogLine is { } newest ? Iso(newest) : null,
            },
            ["here"] = snapshot.Health.CurrentLocationId is { } here ? PlaceIdOf(here, resolver) : null,
            // The build of the newest log read: the game the inventory was last seen in.
            ["game"] = resolver?.LatestBuild is { } build ? describe(build) : null,
            ["categories"] = Categories(),
            ["systems"] = systems,
            ["ships"] = Ships(rows, resolver),
            ["dropped"] = Dropped(rows, resolver, historyPerItem),
            ["deaths"] = Deaths(rows, resolver, historyPerItem),
            ["resets"] = Resets(resolver?.CharacterResets ?? [], describe),
        };
    }

    private static (string System, JsonObject Station) Station(
        string id, List<Row> items, Reconciliation reconciliation, HoldingResolver? resolver)
    {
        var place = resolver?.Places.ByLocationId(id);
        var aliases = items.Select(r => r.PlaceId).Concat(place?.AliasIds ?? [])
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var tallies = aliases.Select(reconciliation.At).ToList();
        var coverage = reconciliation.Coverage.Where(c => aliases.Contains(c.LocationId)).OrderBy(c => c.At).LastOrDefault();

        // The system is the heading the page puts the station under, so the name leaves it out.
        var name = place is null
            ? resolver?.PlaceLabel(id) ?? $"location {id}"
            : place.NameConfirmed ? place.LabelInSystem : $"{place.LabelInSystem} (unconfirmed)";

        var station = new JsonObject
        {
            ["id"] = id,
            ["aliasIds"] = new JsonArray(aliases.Select(a => (JsonNode)JsonValue.Create(a)!).ToArray()),
            ["name"] = name,
            ["resolved"] = place is not null,
            ["counts"] = Tally(tallies.Sum(t => t.Verified), tallies.Sum(t => t.Deduced),
                tallies.Sum(t => t.Stale), tallies.Sum(t => t.Conflict)),
            ["lastActivity"] = LastActivity(items, coverage),
            ["coverage"] = coverage is null ? null : new JsonObject
            {
                ["at"] = Iso(coverage.At),
                ["pagesSeen"] = coverage.PagesSeen,
                ["pages"] = coverage.Pages,
                ["observedItems"] = coverage.ObservedItems,
                ["freightTotal"] = coverage.FreightTotal,
                ["complete"] = coverage.Complete,
            },
            ["items"] = Sorted(items),
        };
        return (place?.System ?? Place.UnknownSystem, station);
    }

    /// <summary>The place a location id belongs to, keyed by its canonical id; an id nothing names stands for itself.</summary>
    private static string PlaceIdOf(string locationId, HoldingResolver? resolver) =>
        resolver?.Places.ByLocationId(locationId)?.Id ?? locationId;

    /// <summary>
    /// The newest thing that happened at the station — a logged move, a sighting or a visit — which the page
    /// opens on when the player's own position names no station. Every time is <see cref="Iso"/>-formatted,
    /// so the newest also sorts last as text.
    /// </summary>
    private static string? LastActivity(List<Row> items, StationCoverage? coverage) =>
        items.SelectMany(r => new[] { r.Json["lastMove"], r.Json["seenAt"] })
            .Select(n => n?.GetValue<string>())
            .Append(coverage is null ? null : Iso(coverage.At))
            .Where(t => t is not null)
            .Max(StringComparer.Ordinal);

    /// <summary>
    /// One entry per ship: by geid when a locker's own geid ties it to one, else by the class the locker
    /// names. Ships in service come first, by name; then the ones a newer ship of their class replaced
    /// (claimed, or lost), most recently seen first, kept as a record of what was last in their lockers.
    /// </summary>
    private static JsonArray Ships(Rows rows, HoldingResolver? resolver)
    {
        var ships = rows.Items.Where(r => r.Kind == RowKind.Ship)
            .GroupBy(r => r.PlaceId, StringComparer.OrdinalIgnoreCase)
            .Select(g => (
                Key: g.Key,
                Name: resolver?.ShipLabel(g.Key) ?? g.Key,
                Replaced: resolver?.IsShipReplaced(g.Key) == true
                    ? resolver.ShipLastSeen(g.Key) ?? g.Max(r => r.Holding!.LastMove)
                    : (DateTimeOffset?)null,
                Rows: g.ToList()))
            .ToList();

        var json = new JsonArray();
        foreach (var ship in ships.Where(s => s.Replaced is null).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                     .Concat(ships.Where(s => s.Replaced is not null).OrderByDescending(s => s.Replaced)))
        {
            var retrieved = resolver?.LastRetrieved(ship.Key);
            json.Add(new JsonObject
            {
                ["id"] = ship.Key,
                ["name"] = ship.Name,
                ["retrievedAt"] = retrieved is { } r ? Iso(r.At) : null,
                ["retrievedAtPlace"] = retrieved?.PlaceLabel,
                ["replacedAt"] = ship.Replaced is { } replaced ? Iso(replaced) : null,
                ["items"] = Sorted(ship.Rows),
            });
        }

        return json;
    }

    /// <summary>
    /// What was dropped, by the place it fell in, newest drop first, so what was just dropped by
    /// mistake is at the top; identical items pooled, newest first. A station goes by several ids — a
    /// drop out of its inventory names one, a drop out of a backpack the one the player last arrived
    /// under — so each is folded into its place first.
    /// </summary>
    private static JsonArray Dropped(Rows rows, HoldingResolver? resolver, int historyPerItem)
    {
        var places = new JsonArray();
        foreach (var place in rows.Items.Where(r => r.Kind == RowKind.Dropped)
                     .GroupBy(r => PlaceIdOf(r.PlaceId, resolver), StringComparer.Ordinal)
                     .Select(g => (Id: g.Key, Newest: g.Max(r => r.Holding!.LastMove), Rows: g.ToList()))
                     .OrderByDescending(p => p.Newest))
        {
            places.Add(new JsonObject
            {
                ["id"] = place.Id,
                ["place"] = place.Id.Length == 0 ? "Unknown place" : resolver?.PlaceLabel(place.Id) ?? $"location {place.Id}",
                ["newest"] = Iso(place.Newest),
                ["items"] = new JsonArray(RowPool.Pool(place.Rows, resolver, historyPerItem)
                    .OrderByDescending(i => i["lastMove"]?.GetValue<string>(), StringComparer.Ordinal)
                    .ThenBy(i => i["name"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase)
                    .Select(i => (JsonNode)i).ToArray()),
            });
        }

        return places;
    }

    /// <summary>
    /// What each death cost, newest death first: what was stored in the backpack and armour on the body,
    /// identical items pooled, in name order. Each death leaves its own body, keyed by <see cref="CorpseKey"/>.
    /// </summary>
    private static JsonArray Deaths(Rows rows, HoldingResolver? resolver, int historyPerItem)
    {
        var deaths = new JsonArray();
        foreach (var death in rows.Items.Where(r => r.Kind == RowKind.LostAtDeath)
                     .GroupBy(r => r.PlaceId, StringComparer.Ordinal)
                     .Select(g =>
                     {
                         CorpseKey.TryParse(g.Key, out var died, out var locationId);
                         return (Key: g.Key, Died: died, LocationId: locationId, Rows: g.ToList());
                     })
                     .OrderByDescending(d => d.Died))
        {
            deaths.Add(new JsonObject
            {
                ["id"] = death.Key,
                ["at"] = death.Died == default ? null : Iso(death.Died),
                ["place"] = death.LocationId.Length == 0 || resolver is null ? "an unknown place" : resolver.PlaceLabel(death.LocationId),
                ["items"] = new JsonArray(RowPool.Pool(death.Rows, resolver, historyPerItem)
                    .OrderBy(i => i["name"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase)
                    .Select(i => (JsonNode)i).ToArray()),
            });
        }

        return deaths;
    }

    /// <summary>
    /// Every character reset, newest first, as the page tells the player about it: when, with which
    /// version of the game, the home chosen, and how many units the tracker cleared.
    /// </summary>
    internal static JsonArray Resets(IReadOnlyList<CharacterResetReport> resets, Func<int, string> describeBuild) =>
        new(resets.Select(r => (JsonNode)new JsonObject
        {
            ["at"] = Iso(r.ResetAt),
            ["build"] = r.Build,
            ["game"] = describeBuild(r.Build),
            ["home"] = r.Home,
            ["cleared"] = r.Cleared,
        }).ToArray());

    /// <summary>The item categories, in the order the quick filters list them.</summary>
    private static JsonArray Categories() =>
        new(ItemCategories.All.Select(c => (JsonNode)new JsonObject
        {
            ["id"] = CategoryId(c),
            ["label"] = ItemCategories.Label(c),
        }).ToArray());

    /// <summary>The key a row and the filters name a category by: "shipParts".</summary>
    internal static string CategoryId(ItemCategory category) => JsonNamingPolicy.CamelCase.ConvertName(category.ToString());

    private static JsonArray Sorted(List<Row> items) =>
        new(items.OrderBy(i => i.Json["name"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase)
            .Select(i => (JsonNode)i.Json).ToArray());

    internal static JsonObject Tally(int verified, int deduced, int stale, int conflict) => new()
    {
        ["verified"] = verified,
        ["deduced"] = deduced,
        ["stale"] = stale,
        ["conflict"] = conflict,
    };

    internal static string Iso(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static string StateName(PlacementState state) => state.ToString().ToLowerInvariant();
}
