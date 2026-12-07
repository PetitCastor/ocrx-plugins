using System.Text.Json;
using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.Ingest;
using ItemTrackerPlugin.Model;
using ItemTrackerPlugin.Naming;
using ItemTrackerPlugin.Reconcile;
using ItemTrackerPlugin.Resolve;
using ItemTrackerPlugin.ViewData;
using Ocrx.Sdk;

namespace ItemTrackerPlugin.Tests;

public sealed class ViewDocumentTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Stored = new(2026, 10, 21, 18, 0, 0, TimeSpan.Zero);

    private static ItemHolding Held(InventoryKind kind, string key, string label, string itemClass = "Drink_a", int quantity = 1) =>
        new(null, itemClass, quantity, [new HoldingLink(kind, key, label)], Stored, "Store", 1.0, false, []);

    private static TrackerState.Snapshot Snapshot(
        IReadOnlyList<(ItemHolding Held, PlacementState State)> items,
        IReadOnlyList<UnknownArrival>? arrivals = null,
        HoldingResolver? resolver = null,
        IReadOnlyList<StationCoverage>? coverage = null,
        IngestHealth? health = null,
        IReadOnlyDictionary<string, string>? typeLabels = null) =>
        new(
            items.Select(i => new NamedHolding(i.Held, new ResolvedName(
                i.Held.ItemClass, i.Held.ItemClass.Replace('_', ' '), NameMatch.None,
                typeLabels?.GetValueOrDefault(i.Held.ItemClass) is { } label
                    ? new WikiItem(i.Held.ItemClass, null, null, null, label, null, null)
                    : null))).ToList(),
            resolver,
            Now,
            health ?? IngestHealth.Empty,
            new Reconciliation(
                items.Select(i => new ReconciledHolding(i.Held, i.State, $"because {i.State}", i.State == PlacementState.Verified ? Now : null)).ToList(),
                arrivals ?? [],
                coverage ?? [new StationCoverage("123", Now, 2, 3, 9, null)],
                Unplaced: 0));

    [Fact]
    public void Stations_ships_and_drops_each_get_their_rows_with_state_and_reason()
    {
        var doc = ViewDocument.Build(Snapshot(
        [
            (Held(InventoryKind.Location, "123", "Keeger", "Drink_a", 2), PlacementState.Verified),
            (Held(InventoryKind.Location, "123", "Keeger", "Gun_b"), PlacementState.Conflict),
            (Held(InventoryKind.Ship, "GLSN_Shiv", "Shiv", "Gun_c"), PlacementState.Deduced),
            (Held(InventoryKind.World, "123", "dropped at Keeger", "Gun_d"), PlacementState.Stale),
            (Held(InventoryKind.Equipped, "", "worn", "Gun_e"), PlacementState.Deduced),
        ]));

        var system = Assert.Single(doc["systems"]!.AsArray());
        var station = Assert.Single(system!["stations"]!.AsArray());
        Assert.Equal(["Drink a", "Gun b"], station!["items"]!.AsArray().Select(i => i!["name"]!.GetValue<string>()));
        var drink = station["items"]![0]!;
        Assert.Equal("verified", drink["state"]!.GetValue<string>());
        Assert.Equal(2, drink["quantity"]!.GetValue<int>());
        Assert.Equal("because Verified", drink["reason"]!.GetValue<string>());
        Assert.Equal("2026-10-29T12:00:00Z", drink["seenAt"]!.GetValue<string>());
        Assert.Null(station["items"]![1]!["seenAt"]);

        Assert.Equal("Gun c", doc["ships"]![0]!["items"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("location 123", doc["dropped"]![0]!["place"]!.GetValue<string>());
        Assert.Equal(1, doc["counts"]!["verified"]!.GetValue<int>());
        Assert.Equal(1, doc["counts"]!["conflict"]!.GetValue<int>());
        Assert.DoesNotContain("Gun e", doc.ToJsonString());
    }

    [Fact]
    public void A_station_with_no_name_shows_its_id_and_sits_under_an_unknown_system()
    {
        var doc = ViewDocument.Build(Snapshot([(Held(InventoryKind.Location, "3058615591", "?"), PlacementState.Deduced)]));

        var system = Assert.Single(doc["systems"]!.AsArray());
        Assert.Equal(Place.UnknownSystem, system!["name"]!.GetValue<string>());
        var station = system["stations"]![0]!;
        Assert.Equal("location 3058615591", station["name"]!.GetValue<string>());
        Assert.False(station["resolved"]!.GetValue<bool>());
    }

    [Fact]
    public void What_the_screen_showed_with_no_ledger_side_is_listed_at_its_station()
    {
        var arrival = new UnknownArrival("777", "CRUZ Dark", null, 2, Now, 1, PlacementState.Verified, "Seen at 777 kiosk");
        var doc = ViewDocument.Build(Snapshot([(Held(InventoryKind.Location, "123", "Keeger"), PlacementState.Deduced)], [arrival]));

        var stations = doc["systems"]![0]!["stations"]!.AsArray();
        Assert.Equal(["location 123", "location 777"], stations.Select(s => s!["name"]!.GetValue<string>()));
        var seen = stations[1]!["items"]![0]!;
        Assert.Equal("CRUZ Dark", seen["name"]!.GetValue<string>());
        Assert.Equal("verified", seen["state"]!.GetValue<string>());
        Assert.Equal("Seen on screen", seen["lastMoveType"]!.GetValue<string>());
        Assert.Equal(1, doc["counts"]!["verified"]!.GetValue<int>());
    }

    [Fact]
    public void A_station_the_game_gave_two_ids_is_one_place_with_both_ids_items_and_counts()
    {
        using var store = new ScratchStore();
        store.Name("111", "Nyx_Kaboos", evidence: 5);
        store.Name("222", "Nyx_Kaboos", evidence: 1);
        store.Vote("111", "system", "Nyx");
        var resolver = HoldingResolver.Load(store.Db);

        var doc = ViewDocument.Build(Snapshot(
            [
                (Held(InventoryKind.Location, "111", "Kaboos", "Drink_a"), PlacementState.Verified),
                (Held(InventoryKind.Location, "222", "Kaboos", "Gun_b", 3), PlacementState.Deduced),
            ],
            resolver: resolver,
            coverage: [new StationCoverage("222", Now, 1, 1, 4, 4)]));

        var system = Assert.Single(doc["systems"]!.AsArray());
        Assert.Equal("Nyx", system!["name"]!.GetValue<string>());
        var station = Assert.Single(system["stations"]!.AsArray())!;
        Assert.Equal("111", station["id"]!.GetValue<string>());
        Assert.Equal(["111", "222"], station["aliasIds"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.Equal(["Drink a", "Gun b"], station["items"]!.AsArray().Select(i => i!["name"]!.GetValue<string>()));
        Assert.Equal(1, station["counts"]!["verified"]!.GetValue<int>());
        Assert.Equal(3, station["counts"]!["deduced"]!.GetValue<int>());
        Assert.True(station["coverage"]!["complete"]!.GetValue<bool>());
        Assert.DoesNotContain("(Nyx)", station["name"]!.GetValue<string>());
    }

    [Fact]
    public void Where_the_player_stands_is_given_as_the_place_its_id_belongs_to()
    {
        using var store = new ScratchStore();
        store.Name("111", "Nyx_Kaboos", evidence: 5);
        store.Name("222", "Nyx_Kaboos", evidence: 1);
        var resolver = HoldingResolver.Load(store.Db);
        var health = IngestHealth.Empty with { CurrentLocationId = "222" };

        var doc = ViewDocument.Build(Snapshot([(Held(InventoryKind.Location, "111", "Kaboos"), PlacementState.Deduced)], resolver: resolver, health: health));

        Assert.Equal("111", doc["here"]!.GetValue<string>());
        Assert.Null(ViewDocument.Build(Snapshot([]))["here"]);
    }

    [Fact]
    public void A_station_is_dated_by_the_newest_move_sighting_or_visit_there()
    {
        var doc = ViewDocument.Build(Snapshot([(Held(InventoryKind.Location, "123", "Keeger"), PlacementState.Deduced)]));
        Assert.Equal("2026-10-29T12:00:00Z", doc["systems"]![0]!["stations"]![0]!["lastActivity"]!.GetValue<string>());

        var unvisited = ViewDocument.Build(Snapshot([(Held(InventoryKind.Location, "456", "Elsewhere"), PlacementState.Deduced)]));
        Assert.Equal("2026-10-21T18:00:00Z", unvisited["systems"]![0]!["stations"]![0]!["lastActivity"]!.GetValue<string>());
    }

    [Fact]
    public void A_visit_shows_how_much_of_the_station_it_covered()
    {
        var doc = ViewDocument.Build(Snapshot([(Held(InventoryKind.Location, "123", "Keeger"), PlacementState.Deduced)]));

        var coverage = doc["systems"]![0]!["stations"]![0]!["coverage"]!;
        Assert.Equal(2, coverage["pagesSeen"]!.GetValue<int>());
        Assert.Equal(3, coverage["pages"]!.GetValue<int>());
        Assert.False(coverage["complete"]!.GetValue<bool>());
    }

    [Fact]
    public void No_snapshot_yet_is_an_empty_document_not_an_error()
    {
        var doc = ViewDocument.Build(TrackerState.Snapshot.Empty);

        Assert.Empty(doc["systems"]!.AsArray());
        Assert.Empty(doc["ships"]!.AsArray());
        Assert.Empty(doc["dropped"]!.AsArray());
        Assert.Empty(doc["deaths"]!.AsArray());
        Assert.Empty(doc["resets"]!.AsArray());
        Assert.Null(doc["game"]);
        Assert.Equal(0, doc["counts"]!["verified"]!.GetValue<int>());
    }

    /// <summary>On a body, what the death cost: stored in the backpack or armour, not the gear itself.</summary>
    private static ItemHolding OnBody(DateTimeOffset died, string locationId, string itemClass, PlacementState state = PlacementState.Deduced, bool inGear = true) =>
        Held(InventoryKind.Corpse, CorpseKey.Format(died, locationId), "on your body", itemClass) with
        {
            Holder = inGear ? new Holding(InventoryKind.Container, "845736965831") : new Holding(InventoryKind.Corpse, CorpseKey.Format(died, locationId)),
            Caveats = [$"left on your body {state}"],
        };

    [Fact]
    public void Only_what_a_death_cost_is_listed_pooled_under_each_death_newest_first()
    {
        using var store = new ScratchStore();
        store.Name("111", "Nyx_Kaboos", evidence: 5);
        var resolver = HoldingResolver.Load(store.Db);
        var first = new DateTimeOffset(2026, 11, 21, 19, 53, 34, TimeSpan.Zero);
        var second = first.AddHours(2);

        var doc = ViewDocument.Build(Snapshot(
            [
                (OnBody(first, "111", "Mag_a"), PlacementState.Deduced),
                (OnBody(first, "111", "Mag_a", PlacementState.Stale), PlacementState.Stale),
                (OnBody(first, "111", "Backpack_b", inGear: false), PlacementState.Deduced),
                (OnBody(second, "", "Multitool_c"), PlacementState.Deduced),
            ],
            resolver: resolver));

        var deaths = doc["deaths"]!.AsArray();
        Assert.Equal(["2026-11-21T21:53:34Z", "2026-11-21T19:53:34Z"], deaths.Select(d => d!["at"]!.GetValue<string>()));
        Assert.Equal("an unknown place", deaths[0]!["place"]!.GetValue<string>());
        Assert.Contains("Kaboos", deaths[1]!["place"]!.GetValue<string>());

        // The worn backpack came back at the respawn; the two magazines in it did not, and are one line.
        var mags = Assert.Single(deaths[1]!["items"]!.AsArray())!;
        Assert.Equal("Mag a", mags["name"]!.GetValue<string>());
        Assert.Equal(2, mags["quantity"]!.GetValue<int>());
        Assert.Equal("stale", mags["state"]!.GetValue<string>());
        Assert.Equal(2, mags["caveats"]!.AsArray().Count);
        Assert.DoesNotContain("Backpack b", doc.ToJsonString());
        Assert.Empty(doc["systems"]!.AsArray());
    }

    [Fact]
    public void Drops_are_pooled_by_kind_under_their_place_newest_drop_first()
    {
        var doc = ViewDocument.Build(Snapshot(
        [
            (Held(InventoryKind.World, "123", "dropped at Keeger", "Gun_d"), PlacementState.Deduced),
            (Held(InventoryKind.World, "123", "dropped at Keeger", "Gun_d") with { LastMove = Stored.AddHours(1) }, PlacementState.Deduced),
            (Held(InventoryKind.World, "456", "dropped at Levski", "Drink_a") with { LastMove = Stored.AddHours(2) }, PlacementState.Deduced),
        ]));

        var places = doc["dropped"]!.AsArray();
        Assert.Equal(["456", "123"], places.Select(p => p!["id"]!.GetValue<string>()));
        Assert.Equal("2026-10-21T20:00:00Z", places[0]!["newest"]!.GetValue<string>());
        var guns = Assert.Single(places[1]!["items"]!.AsArray())!;
        Assert.Equal(2, guns["quantity"]!.GetValue<int>());
        Assert.Equal("2026-10-21T19:00:00Z", guns["lastMove"]!.GetValue<string>());
    }

    [Fact]
    public void A_dropped_rifle_keeps_its_parts_and_its_own_line_and_a_drop_nobody_placed_is_at_an_unknown_place()
    {
        // The DeathTests lines make the ledger know the rifle carries its magazine as a part.
        using var store = new ScratchStore();
        string Worn(string ts, string entity, string cls, string geid, string port) =>
            $"<2026-11-21T{ts}Z> [Notice] <AttachmentReceived> Player[Pilot] Attachment[{entity}, {cls}, {geid}] " +
            $"Status[persistent] Port[{port}] Elapsed[0.000018] [Team_CoreGameplayFeatures][Inventory]";
        File.WriteAllText(Path.Combine(store.Folder, "Game.log"), string.Join("\n",
            DeathTests.DeathLog[0],
            Worn("18:56:10.621", "behr_rifle_ballistic_03_784862306928", "behr_rifle_ballistic_03", "784862306928", "wep_stocked_3"),
            Worn("18:56:10.622", "behr_rifle_ballistic_03_mag_784862306929", "behr_rifle_ballistic_03_mag", "784862306929", "magazine_attach"),
            DeathTests.CorpseLine("behr_rifle_ballistic_03_784862306928", "behr_rifle_ballistic_03", "wep_stocked_3"),
            DeathTests.CorpseLine("behr_rifle_ballistic_03_mag_784862306929", "behr_rifle_ballistic_03_mag", "magazine_attach")) + "\n");
        new LogIngestor(store.Db, store.Folder).IngestAll();
        var resolver = HoldingResolver.Load(store.Db, DateTimeOffset.Parse("2026-11-21T20:00:00Z"));
        Assert.True(resolver.HasParts("784862306928"));

        HoldingLink ground = new(InventoryKind.World, "123", "dropped at Keeger");
        ItemHolding Dropped(string? geid, string itemClass, params HoldingLink[] chain) =>
            new(geid, itemClass, 1, [.. chain, ground], Stored, "Drop", 1.0, false, []);

        var doc = ViewDocument.Build(Snapshot(
            [
                (Dropped("784862306928", "behr_rifle_ballistic_03"), PlacementState.Deduced),
                (Dropped("784862306929", "behr_rifle_ballistic_03_mag",
                    new HoldingLink(InventoryKind.Container, "784862306928", "on behr_rifle_ballistic_03")), PlacementState.Deduced),
                (Dropped(null, "behr_rifle_ballistic_03"), PlacementState.Verified),
                (Held(InventoryKind.World, "", "dropped in the world", "Drink_a"), PlacementState.Deduced),
            ],
            resolver: resolver));

        var places = doc["dropped"]!.AsArray();
        Assert.Equal(["Unknown place", "location 123"], places.Select(p => p!["place"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        var keeger = places.Single(p => p!["id"]!.GetValue<string>() == "123")!["items"]!.AsArray();
        // The rifle with parts is a line of its own, not pooled with the other rifle; its magazine is no drop.
        Assert.Equal([1, 1], keeger.Select(i => i!["quantity"]!.GetValue<int>()));
        Assert.DoesNotContain(keeger, i => i!["itemClass"]!.GetValue<string>() == "behr_rifle_ballistic_03_mag");
    }

    [Fact]
    public void A_ship_a_newer_one_of_its_class_replaced_is_kept_as_history_after_the_ships_in_service()
    {
        using var store = new ScratchStore();
        var claimed = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        store.Ship("1000", "GLSN_Shiv", lastSeen: claimed, retrieved: claimed);
        store.Ship("5000", "GLSN_Shiv", lastSeen: claimed.AddDays(3), retrieved: claimed.AddDays(3));
        store.Ship("3000", "ANVL_Asgard", lastSeen: claimed.AddDays(1));
        var resolver = HoldingResolver.Load(store.Db);

        var doc = ViewDocument.Build(Snapshot(
            [
                (Held(InventoryKind.Ship, "1000", "Shiv", "Gun_old"), PlacementState.Deduced),
                (Held(InventoryKind.Ship, "5000", "Shiv", "Gun_new"), PlacementState.Deduced),
                (Held(InventoryKind.Ship, "3000", "Asgard", "Drink_a"), PlacementState.Deduced),
            ],
            resolver: resolver));

        var ships = doc["ships"]!.AsArray();
        Assert.Equal(["3000", "5000", "1000"], ships.Select(s => s!["id"]!.GetValue<string>()));
        Assert.Equal(["ANVL_Asgard", "GLSN_Shiv", "GLSN_Shiv"], ships.Select(s => s!["name"]!.GetValue<string>()));
        Assert.Null(ships[0]!["replacedAt"]);
        Assert.Null(ships[1]!["replacedAt"]);
        Assert.Equal("2026-11-01T10:00:00Z", ships[2]!["replacedAt"]!.GetValue<string>());
        Assert.Equal("2026-11-04T10:00:00Z", ships[1]!["retrievedAt"]!.GetValue<string>());
    }

    [Fact]
    public void A_bought_item_is_tagged_with_its_newest_purchase_and_price()
    {
        using var store = new ScratchStore();
        File.WriteAllText(
            Path.Combine(store.Folder, "Game.log"),
            string.Join("\n", ShopPurchaseTests.Arrived, ShopPurchaseTests.Bought, ShopPurchaseTests.Answered) + "\n");
        new LogIngestor(store.Db, store.Folder).IngestAll();
        var resolver = HoldingResolver.Load(store.Db, DateTimeOffset.Parse("2026-11-22T13:00:00Z"));
        var mags = Assert.Single(resolver.ResolveAll());

        var doc = ViewDocument.Build(Snapshot(
            [(mags, PlacementState.Deduced), (Held(InventoryKind.Location, mags.Root!.Key, "Truckstop", "Drink_a"), PlacementState.Deduced)],
            resolver: resolver));

        var items = doc["systems"]![0]!["stations"]![0]!["items"]!.AsArray();
        var bought = items.Single(i => i!["itemClass"]!.GetValue<string>() == mags.ItemClass)!;
        Assert.True(bought["bought"]!.GetValue<bool>());
        var purchase = bought["purchase"]!;
        Assert.Equal("2026-11-22T12:50:25Z", purchase["at"]!.GetValue<string>());
        Assert.Equal("SCShop_LiveFire_Truckstop02-001", purchase["shop"]!.GetValue<string>());
        Assert.Equal(31, purchase["quantity"]!.GetValue<int>());
        Assert.Equal(9083m, purchase["price"]!.GetValue<decimal>());
        Assert.Equal(1, purchase["count"]!.GetValue<int>());

        var drink = items.Single(i => i!["itemClass"]!.GetValue<string>() == "Drink_a")!;
        Assert.False(drink["bought"]!.GetValue<bool>());
        Assert.Null(drink["purchase"]);
    }

    [Fact]
    public void Every_item_names_its_category_and_the_document_lists_them_in_filter_order()
    {
        var doc = ViewDocument.Build(Snapshot(
            [
                (Held(InventoryKind.Location, "123", "Keeger", "rsi_helmet"), PlacementState.Deduced),
                (Held(InventoryKind.Location, "123", "Keeger", "crlf_medgun_vial_01"), PlacementState.Deduced),
                (Held(InventoryKind.Location, "123", "Keeger", "Mystery_x"), PlacementState.Deduced),
            ],
            typeLabels: new Dictionary<string, string> { ["rsi_helmet"] = "Helmet (Armor)", ["crlf_medgun_vial_01"] = "Weapon Attachment" }));

        Assert.Equal(
            ["armor", "clothing", "weapons", "consumables", "shipParts", "other"],
            doc["categories"]!.AsArray().Select(c => c!["id"]!.GetValue<string>()));
        Assert.Equal("Ship parts", doc["categories"]![4]!["label"]!.GetValue<string>());
        var items = doc["systems"]![0]!["stations"]![0]!["items"]!.AsArray();
        Assert.Equal(["consumables", "other", "armor"], items.Select(i => i!["category"]!.GetValue<string>()));
    }

    [Fact]
    public void The_status_line_names_the_game_of_the_newest_log()
    {
        using var store = new ScratchStore();
        store.Session("Game-1.log", 12344265, new DateTimeOffset(2026, 8, 4, 10, 0, 0, TimeSpan.Zero));
        store.Session("Game-2.log", 12519617, new DateTimeOffset(2026, 8, 27, 0, 30, 0, TimeSpan.Zero));
        var snapshot = Snapshot([], resolver: HoldingResolver.Load(store.Db));

        Assert.Equal("SC 12519617", ViewDocument.Build(snapshot, describeBuild: b => $"SC {b}")["game"]!.GetValue<string>());
    }

    [Fact]
    public void A_character_reset_is_reported_with_the_game_it_came_with_its_home_and_what_it_cleared()
    {
        using var store = new ScratchStore();
        store.Name("111", "Nyx_Kaboos", evidence: 5);
        store.Session("Game-1.log", 12344265, new DateTimeOffset(2026, 8, 4, 10, 0, 0, TimeSpan.Zero));
        store.Session("Game-2.log", 12519617, new DateTimeOffset(2026, 8, 27, 0, 30, 0, TimeSpan.Zero),
            resetAt: new DateTimeOffset(2026, 8, 27, 0, 37, 38, TimeSpan.Zero), firstLocationId: "111");
        var snapshot = Snapshot([], resolver: HoldingResolver.Load(store.Db));

        var reset = Assert.Single(ViewDocument.Build(snapshot, describeBuild: b => $"SC {b}")["resets"]!.AsArray())!;

        Assert.Equal("2026-08-27T00:37:38Z", reset["at"]!.GetValue<string>());
        Assert.Equal(12519617, reset["build"]!.GetValue<int>());
        Assert.Equal("SC 12519617", reset["game"]!.GetValue<string>());
        Assert.Contains("Kaboos", reset["home"]!.GetValue<string>());
        Assert.Equal(0, reset["cleared"]!.GetValue<int>());
    }

    [Fact]
    public void The_fixture_the_page_is_tested_with_has_the_keys_the_plugin_writes()
    {
        using var store = new ScratchStore();
        File.WriteAllText(
            Path.Combine(store.Folder, "Game.log"),
            string.Join("\n", ShopPurchaseTests.Arrived, ShopPurchaseTests.Bought, ShopPurchaseTests.Answered) + "\n");
        new LogIngestor(store.Db, store.Folder).IngestAll();
        var resolver = HoldingResolver.Load(store.Db, DateTimeOffset.Parse("2026-11-22T13:00:00Z"));
        var mags = Assert.Single(resolver.ResolveAll());
        var built = ViewDocument.Build(Snapshot(
        [
            (mags, PlacementState.Verified),
            (Held(InventoryKind.Ship, "GLSN_Shiv", "Shiv"), PlacementState.Deduced),
            (Held(InventoryKind.World, "123", "dropped at Keeger"), PlacementState.Stale),
            (OnBody(Stored, "123", "Mag_a"), PlacementState.Deduced),
        ], resolver: resolver, coverage: [new StationCoverage(mags.Root!.Key, Now, 2, 3, 9, null)]), describeBuild: b => $"SC {b}");
        var resets = ViewDocument.Resets([new CharacterResetReport(Stored, 12519617, "Area18", 3)], b => $"SC {b}");
        var fixture = JsonNode.Parse(File.ReadAllText(FixturePath()))!.AsObject();

        Assert.Equal(Keys(built), Keys(fixture));
        Assert.Equal(Keys(built["systems"]![0]!), Keys(fixture["systems"]![0]!));
        Assert.Equal(Keys(built["systems"]![0]!["stations"]![0]!), Keys(fixture["systems"]![0]!["stations"]![0]!));
        Assert.Equal(Keys(built["systems"]![0]!["stations"]![0]!["coverage"]!), Keys(fixture["systems"]![0]!["stations"]![0]!["coverage"]!));
        Assert.Equal(Keys(built["systems"]![0]!["stations"]![0]!["items"]![0]!), Keys(fixture["systems"]![0]!["stations"]![0]!["items"]![0]!));
        Assert.Equal(Keys(built["ships"]![0]!), Keys(fixture["ships"]![0]!));
        Assert.Equal(Keys(built["dropped"]![0]!), Keys(fixture["dropped"]![0]!));
        Assert.Equal(Keys(built["deaths"]![0]!), Keys(fixture["deaths"]![0]!));
        Assert.Equal(Keys(built["categories"]![0]!), Keys(fixture["categories"]![0]!));
        Assert.Equal(Keys(resets[0]!), Keys(fixture["resets"]![0]!));
        Assert.Equal(Keys(built["counts"]!), Keys(fixture["counts"]!));

        // Every list of items carries the same row, and a bought one its purchase.
        var bought = built["systems"]![0]!["stations"]![0]!["items"]![0]!;
        foreach (var items in new[] { fixture["ships"]![0]!, fixture["dropped"]![0]!, fixture["deaths"]![0]! })
            Assert.Equal(Keys(bought), Keys(items["items"]![0]!));
        var fixtureBought = fixture["systems"]!.AsArray().SelectMany(s => s!["stations"]!.AsArray())
            .SelectMany(s => s!["items"]!.AsArray()).First(i => i!["purchase"] is not null)!;
        Assert.Equal(Keys(bought["purchase"]!), Keys(fixtureBought["purchase"]!));
    }

    [Fact]
    public void The_shipped_view_sits_beside_the_exe_and_loads_nothing_from_outside()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "view");

        Assert.True(File.Exists(Path.Combine(dir, "index.html")));
        foreach (var file in Directory.EnumerateFiles(dir))
            Assert.DoesNotMatch(@"(?i)(https?:)?//[a-z0-9.-]+\.[a-z]{2,}", File.ReadAllText(file));
    }

    [Fact]
    public void The_page_needs_no_inline_script_its_policy_would_block()
    {
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "view", "index.html"));

        Assert.Contains("default-src 'self'", html, StringComparison.Ordinal);
        Assert.DoesNotContain("onclick=", html, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("<script type=\"module\" src=\"main.js\"></script>", html);
        Assert.DoesNotMatch(@"<script(?![^>]*\bsrc=)", html);
    }

    private static string[] Keys(JsonNode node) => node.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal).ToArray();

    private static string FixturePath([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "ItemTrackerView", "fixtures", "view-data.json"));
}
