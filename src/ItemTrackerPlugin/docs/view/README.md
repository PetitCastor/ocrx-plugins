# What the user sees (TASK-IT-06)

Two places, and the rule that decides them: actions happen in game, out of game the ledger is read-only.
There is no browser, no web server in the plugin and no way to edit a placement by hand; a typed number
is not an observation. The page's Settings tab changes the tracker's settings, never the ledger.

## In game: the overlay status

`Overlay/InventoryStatus` produces one line while a kiosk or a ship locker is open, and nothing
otherwise. The line goes out as a `CaptureRecord` with a `status` field; the SDK overlay draws it with
its own look and its own 9-cell position (`TrackerConfig` sets only the template `{status}`,
`lingerMs: 0` and a 14 pt font, because the SDK's 24 pt cuts a line that wraps; there is no other
per-plugin styling and no overlay setting here).

| Screen | Line |
|---|---|
| Kiosk, station known | `Keeger kiosk · p.2/5 · 14 ✓ · 1 ⚠` (`✓` verified, `⚠` conflict, `n stale` only when there are some) |
| Kiosk, station not known | `Kiosk · p.2/5` |
| Ship locker | `SHIV locker · p.1/2` |
| A page turns fully verified | `Keeger kiosk · page 2 verified ✓` for 4 s, once per page per visit |
| Anything else | cleared, after 3 ticks without an inventory header |

The open station is the one the log last said was opened (`ReconcileSources.LatestOpened`); its counts
and the per-page verification come from the latest reconciliation (`Reconciliation.At`,
`Reconciliation.Pages`). A page is verified when every kind of item the screen last showed on it has
all its placements at that station verified.

Every record the plugin emits reaches every sink, and the SDK overlay writes a record that lacks the
template's field as its raw text, so `StatusOnlySink` stands in front of it and lets only status lines
and clears through. Without it each hover would flash its JSON on screen.

## Out of game: the plugin's page in the OCRX window

The plugin has a page (`IOcrxPlugin.HasPage`, SDK page contract of Ocrx.Sdk 2.11): `view/` beside the
executable, which OCRX 3.0.0 and later show inside their own window, from the plugin's icon in the left
bar, and in a pop-out. The plugin opens no window and puts no icon in the notification area; Item
Tracker 1.1's window, its tray icon and its two settings ("Open window at startup", "Window theme")
went with 1.2.0. An engine older than 3.0.0 ignores the page: the tracker, the in-game line and the
panel's two settings keep working, with no page to show.

OCRX shows the page in a sandboxed frame with an opaque origin, serves only the files of `view/`, and
relays messages between the page and the plugin without reading them. The page loads the SDK's bridge
first (`ocrx-page.js`, put in `view/` by the Ocrx.Sdk package at build time, not kept in the
repository) and talks only through it: `ocrx.post` to the plugin, `ocrx.onMessage` from it. The page's
colours follow the OCRX window's theme, which the bridge sets as `data-ocrx-theme` on the root element.

The plugin's side is `Page/`. `ItemTracker.OnPageMessage` receives what the page posts; everything it
sends goes through `Page/PageChannel`, in order: state through `PostToPageAsync`, which the SDK keeps
per message `type` and replays to every page that opens later (first open, reload, pop-out, a page still
open across a reconnect), and one-shot replies through `SendToPageAsync`. After every snapshot rebuild
`Page/ViewFeed` posts the document, wrapped as `{ "type": "ocrx:view-data", "data": ... }`. The relay caps one message at 1 MiB
(`PluginPage.MaxMessageBytes`); the whole history of a real install (134 logs, 1,262 moves, no
inception date) made a 129,376-byte document on 2026-12-12, so every move kept per item still goes. A
larger one would be refused and logged by `PageChannel`, and the page would keep what it showed.
A replay feeds no page.

The frame allows no browser storage (`localStorage` throws), so what the page used to keep there, the
place picked and the reset notice closed, it asks the plugin to remember (`remember`), which keeps it in
`page-memory.json` in the data root (`Page/PageMemory`) and posts it back as
`{ "type": "ocrx:view-memory", "data": { "place", "resetSeen" } }`. It arrives after the first draw and
fills only what that opening has not chosen yet.

The page is plain ES modules (`model.js` pure rules, `dom.js` the one node maker, `render.js` DOM,
`settings.js` the Settings tab, `main.js` entry). Everything the document says reaches the page through
`textContent`, never as markup. Tabs: Locations, Ships, Dropped (search leads), Lost at death, and
Settings (below). Each item tab can be searched
by text. The list shows names and quantities only; an item's state lives in its detail, with why, the
last time it was seen on screen, and its recent movements. The header (title, tabs, search, pickers,
quick filters) and the status line at the foot stay put and only the list and the detail scroll.

Tabs, as `inventory-tracker`'s pages had them:

- **Locations**, below.
- **Ships**: one section per ship, by geid when a locker's own geid ties it to one (`Resolve/ShipFleet`),
  else by the class the locker names, each with where and when it was last called out. A ship a newer
  one of its class replaced (claimed, or lost) moves under **History**, with when it was last seen: its
  lockers' contents are gone, and the list is what was last in them.
- **Dropped**: by the place the item fell in, every id of a station folded into one place, newest drop
  first; identical items pooled into one line, newest first. The parts of a dropped item are not listed.
- **Lost at death**: one section per death ("Died at … · time"), newest first; what was stored in the
  backpack and armour on the body, pooled, in name order (`HoldingResolver.IsLostAtDeath`). The worn gear
  itself, and what hangs on it, came back at the respawn and is not listed.

A pooled line stands for every unit of one class (an item with parts stays a line of its own): its
quantity is their sum, its state the least sure one's, with that one's reason, and its movements and
caveats are all of theirs.

Quick filters sit under the search: All, each item category with units in what is listed
(`Naming/ItemCategories`, in its order), and Bought once something was. They combine with the search
and with each other and hold across tabs and places; one chosen stays offered at 0 so it can be turned
off. Each counts what choosing it would show, with the other filter as it stands (with Bought on,
Weapons counts the bought weapons). At Locations they narrow the places on offer as a search does, and
count the units at the place on show. A chip pressed from the keyboard keeps the focus through the redraw. A bought item carries a "bought" tag in the list; its detail says the newest purchase of its kind:
how many, at which shop, when, for how much when the log said (a missing price is left out, not shown as
free), where it was delivered, and how many purchases there were.

A character reset is told once, above the list, as the standalone tracker's popup did: when, with which
game version, the home chosen and how many items the tracker cleared. It shows while the reset is under
30 days older than the document; OK closes it, and the plugin keeps that for the page with the place (`Page/PageMemory`).

The status line names the game the newest log was written by (`GameVersionCatalog.Describe` of
`HoldingResolver.LatestBuild`: the launcher's version when its logs name the build, else the build) and
the time of the newest log line read.

Locations shows one station at a time, picked with two dropdowns above the list, System then Place, as
`inventory-tracker`'s pickers were. Each place option carries its units and "you are here" for where the
logs last placed the player. Changing system opens the place there the player stands at, else the one
something last happened at. A search keeps only the systems and places with a match, each with the units
that matched, and moves to the first one when the place on show has none; the place picked comes back
once the search is cleared. The page opens on the place picked last (kept for it by the plugin, see above;
the page works the same without it), else where the player is (`here`), else the place
something last happened at. A station the game's text has not named yet says so, with its id.

### The Settings tab

Everything the engine's Settings panel offers for the plugin, plus what it has no control for, so the
page is enough on its own. Both edit the same `settings.json` through the same `TrackerOptions` calls;
an edit on either side shows on the other (the panel from the plugin's next tick, since the SDK's
services belong to the host loop).

- **Logs**: the game log folder (text, with "Browse…", a native folder picker the plugin opens, since a page in a sandboxed frame cannot (`Page/FolderPicker`); blank
  finds it) and the **inception date** (a date picker, with "Clear" to read the whole history; a
  character reset moves it to the day of the reset, forward only, and **Set to last patch reset** puts
  back the day of the newest reset in the logs when a date set too late hides it). Both wait for **Save and rebuild**, which wipes the
  ledger and reads the logs again; an edit stays as typed while the plugin's updates arrive, and stays
  after a refused save (a folder that does not exist) with the reason. **Rescan logs now** runs one
  ingest pass without wiping anything.
- **Names**: when the item names and the place list were last downloaded from the wiki, and **Refresh
  from wiki**: items, then places, then a rebuild (`WikiRefreshCallerPipeline`). A failure says which
  part and leaves raw class names in place.

The page asks with `ocrx.post({ "type": "ocrx:command", "command": ... })`
(`Page/ViewCommand`: `saveLogSource`, `refreshWiki`, `rescanLogs`, `browseLogDir`, `remember`); the
plugin drops anything malformed whole, and a request that arrives before the tracker has started.
`Page/PageSettings` runs each request on the pool, drops a long action asked for again
while it runs, and answers with `{ "type": "ocrx:view-settings", "data": ... }` (`Page/SettingsMessage`)
after every change and on start, kept for pages that open later; the folder picker answers, once only, `{ "type": "ocrx:folder-picked", "path" }`.
A save carries a `request` number (random start per page load) that `savedRequest` hands back however
the save ended, so the page lets go of exactly what it sent and keeps anything typed since. The last
reset comes in the same message (`lastReset`, the wipe date it calls for, `findingReset` and
`resetSearchFailed`): `Ingest/CharacterResetFinder` reads every log up to its first spawn, whatever the
wipe date, and applies the resolver's rule (a creator before any spawn of a newly updated build), when
the tracker starts and after each save, rescan or panel edit. It keeps what it read from rotated logs, and
a reset found for a folder no longer in effect is dropped. A ledger
update does not redraw the Settings tab, so an open date picker or dropdown stays open. Writes of
`settings.json` from the panel and the tab take turns (`TrackerOptions`), so neither undoes the other.
The view document and the settings are kept apart (two message types), so one never redraws the other.

### The document (`schema` 2)

`ViewData/ViewDocument` is the one place that builds it. `systems[].stations[].items[]`, `ships[].items[]`,
`dropped[].items[]` and `deaths[].items[]` carry rows of `name, itemClass, quantity, state, reason, seenAt,
lastMove, lastMoveType, where, caveats[], history[], category, bought, purchase`, with up to 8 moves per
item. `category` is a key of `categories[]` (`{id, label}`, in filter order); `purchase` is null, or the
newest purchase of the item's class: `at, shop, quantity, price` (null when the log gave none), `place,
count`. `ships[]` carry `id, name, retrievedAt, retrievedAtPlace, replacedAt` (null while in service),
ships in service first; `dropped[]` carry `id` (the place's canonical id, `""` when unknown), `place`,
`newest`; `deaths[]` carry `id` (the corpse key), `at`, `place`. `resets[]` is every character reset,
newest first: `at, build, game, home, cleared`. `game` is the status line's text, or null.

A station is a place of the catalogue, not a location id: the game re-issues a station's id from time to
time, and every id that resolves to the same place (`Place.AliasIds`) is one station, keyed by the
place's canonical id, with its items, counts and latest visit taken across all of them. Each station
carries `aliasIds[]`, a `name` without the system (the system is its heading), and `lastActivity`, the
newest move, sighting or visit there. `here` is the place the newest log's `session.cur_loc_id` belongs
to (`IngestHealth.CurrentLocationId`), or null; it can name somewhere that is not a station, such as open
space, and the page then ignores it.

Tests: `tests/ItemTrackerPlugin.Tests/ViewDocumentTests.cs` (the document, the shipped page),
`ViewMessageTests`, `ViewCommandTests`, `SettingsMessageTests`, `PageSettingsTests` (the Settings tab's
rules), `PageChannelTests`, `ItemTrackerPageTests` (what a page that opens gets, and what its requests
do, through `Ocrx.Sdk.Testing`'s `FakePluginServices`) and
`tests/ItemTrackerView/` (the page, on `node --test` with a fake DOM and a fixture document whose
keys a C# test pins to the real ones).
