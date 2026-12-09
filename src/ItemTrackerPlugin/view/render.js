// Builds the Item Tracker view into a DOM. Everything the document says reaches the page through
// textContent, never as markup, because item names come off the screen and out of the game's files.
// The view only looks at the ledger: there is no control that changes it. The inputs of the item tabs
// are the system and place pickers, the search box and the quick filters, which choose and filter what
// is shown, and the button that closes the reset notice. The Settings tab (settings.js) is the one
// place the page asks the plugin for anything, and what it changes is settings, never the ledger.

import { el } from "./dom.js";
import { renderSettings } from "./settings.js";
import {
  TABS, byPlace, choosePlace, entries, filtering, formatTime, placeTree, purchaseText, quickFilters, searched,
  stateHelp, stateLabel, unreadReset, visible,
} from "./model.js";

export const SETTINGS_TAB = "settings";

const SHIPS_NOTE =
  "Each ship's lockers are tied to it by the ids the game gives them. A locker no known ship accounts for is grouped under the model its name gives.";
const HISTORY_NOTE =
  "Ships replaced by a newer one of the same class, after a claim or a loss. What was in their lockers is gone; this is what was last seen there.";
const DROPPED_NOTE =
  "Items left on the ground are search leads: the game despawns what lies outside a hangar. Items dropped from a holster or another equipment slot do not appear here: the game logs no drop for them.";
// The game lists what hung on the body, never what was inside the backpack or armour, and the respawn
// gives the listed gear back: what was inside is what the tracker last saw go in.
const DEATHS_NOTE =
  "What was in your backpack and armour when you died. The gear you wore comes back when you respawn, so it is not listed, and a death in a station or landing zone leaves no body: the game gives everything back. Items stay here until you loot them back. The game removes your body after a while and does not log when.";

function stateBadge(doc, state) {
  const badge = el(doc, "span", `badge badge-${state}`, stateLabel(state));
  badge.setAttribute("title", stateHelp(state));
  return badge;
}

/**
 * @param {Element} root where to build; its children are replaced
 * @param {object} options
 * @param {Document} options.doc the document to create nodes with
 * @param {object|null} options.data the plugin's document, or null before the first one arrives
 * @param {object|null} [options.settings] the settings in effect, or null before the plugin has sent them
 * @param {{logDir: string, inceptionDate: string, dirty: boolean}} [options.draft] the log source being edited
 * @param {{tab: string, query: string, selected: string|null, place: string|null, category: string|null,
 *   bought: boolean, resetSeen: string|null}} options.ui
 * @param {{tab: Function, query: Function, select: Function, place: Function, category: Function,
 *   bought: Function, dismissReset: Function, settings: object}} options.on
 */
export function renderView(root, { doc, data, settings = null, draft = { logDir: "", inceptionDate: "", dirty: false }, ui, on }) {
  const shell = el(doc, "div", "shell");
  const head = header(doc, ui, on);
  shell.append(head);

  // Settings work before the first read of the logs: a wrong log folder is why there would be none.
  if (ui.tab === SETTINGS_TAB) {
    const body = el(doc, "div", "body");
    body.append(renderSettings(doc, settings, draft, on.settings));
    shell.append(body);
    if (data) shell.append(statusLine(doc, data));
    root.replaceChildren(shell);
    return;
  }

  if (!data) {
    shell.append(el(doc, "p", "empty", "Waiting for the tracker's first read of your logs."));
    root.replaceChildren(shell);
    return;
  }

  const all = entries(data);
  let list = visible(all, ui);
  // What the quick filters count: the search's matches, at the place on show for Locations.
  let offered = searched(all, ui);

  if (ui.tab === "locations") {
    // One station at a time, picked by system then place above the list, as inventory-tracker did:
    // every station in one long page stops being readable once things are stored in several places.
    const systems = placeTree(data, list, filtering(ui));
    const shown = choosePlace(systems, ui.place, data.here);
    list = list.filter((e) => e.placeId === shown);
    offered = offered.filter((e) => e.placeId === (shown ?? ui.place));
    if (systems.length) head.append(pickers(doc, systems, shown, data.here, on));
  }
  const chips = filterChips(doc, quickFilters(data, offered, ui), ui, on);
  if (chips) head.append(chips);

  const reset = unreadReset(data, ui.resetSeen);
  if (reset) shell.append(resetNotice(doc, reset, on));

  // The header stays put; only the list (and the detail beside it) scrolls.
  const body = el(doc, "div", "body");
  // An item the search, or a jump to another place, took off the list keeps no detail open beside it.
  const selected = list.find((e) => e.id === ui.selected);
  body.append(listPane(doc, data, all, list, ui, on));
  if (selected) body.append(detailPane(doc, selected, data.categories, on));
  shell.append(body, statusLine(doc, data));
  root.replaceChildren(shell);
}

/**
 * Quick filters over the list: All, every category with something in it, and Bought once something
 * was. They combine with the search and with each other, and stay set across tabs and places.
 */
function filterChips(doc, filters, ui, on) {
  if (filters.categories.length === 0 && filters.bought === null) return null;
  const row = el(doc, "div", "chips");
  row.setAttribute("role", "group");
  row.setAttribute("aria-label", "Filter by category");
  const chip = (key, label, count, on_, pick) => {
    // Each chip has a class of its own, so the one pressed gets the focus back after the redraw.
    const button = el(doc, "button", `${on_ ? "chip chip-on" : "chip"} chip-${key}`, label);
    button.setAttribute("type", "button");
    button.setAttribute("aria-pressed", String(on_));
    if (count !== null) button.append(el(doc, "span", "chip-count", count));
    button.onclick = pick;
    row.append(button);
  };
  chip("all", "All", null, !ui.category, () => on.category(null));
  for (const c of filters.categories) {
    chip(c.id, c.label, c.count, ui.category === c.id, () => on.category(ui.category === c.id ? null : c.id));
  }
  if (filters.bought !== null) chip("bought", "Bought", filters.bought, ui.bought, () => on.bought(!ui.bought));
  return row;
}

/**
 * A character reset starts the player over without a log line; the tracker started over too, and says
 * so once, because the lists would otherwise just look emptied. Closing it is remembered by the page.
 */
function resetNotice(doc, reset, on) {
  const box = el(doc, "section", "notice");
  box.setAttribute("role", "status");
  const home = reset.home ? ` and chose ${reset.home} as your home location` : "";
  const cleared = reset.cleared > 0
    ? ` and cleared the ${reset.cleared.toLocaleString("en-US")} item(s) it knew about before the reset`
    : "";
  box.append(
    el(doc, "h2", "notice-title", "Character reset"),
    el(doc, "p", "", `On ${String(reset.at).slice(0, 10)}, with ${reset.game}, you reset your character${home}.`),
    el(doc, "p", "", `The tracker started over with it${cleared}. It now shows only what the logs have shown since: ` +
      "open your new home's inventory and gear up, and each item reappears as you move it. " +
      "The inception date in Settings moves to the day of the reset."),
  );
  const ok = el(doc, "button", "notice-ok", "OK");
  ok.setAttribute("type", "button");
  ok.onclick = () => on.dismissReset(reset.at);
  box.append(ok);
  return box;
}

/** The foot of the window: the game the inventory was last seen in, and how fresh the logs read are. */
function statusLine(doc, data) {
  const foot = el(doc, "footer", "status");
  if (data.game) {
    const game = el(doc, "span", "status-item status-game", data.game);
    game.setAttribute("title", "Game build of the newest log read");
    foot.append(game);
  }
  if (data.ledger?.newestLogLine) foot.append(el(doc, "span", "status-item", `Newest log line ${formatTime(data.ledger.newestLogLine)}`));
  return foot;
}

function header(doc, ui, on) {
  const head = el(doc, "header", "head");
  head.append(el(doc, "h1", "title", "Item Tracker"));

  const tabs = el(doc, "nav", "tabs");
  const tabButton = (id, label, extra) => {
    const button = el(doc, "button", `${id === ui.tab ? "tab tab-on" : "tab"}${extra}`, label);
    button.setAttribute("type", "button");
    button.onclick = () => on.tab(id);
    tabs.append(button);
  };
  for (const tab of TABS) tabButton(tab.id, tab.label, "");
  // Not one of TABS: it lists no items, so the search and the filters do not apply to it.
  tabButton(SETTINGS_TAB, "Settings", " tab-settings");
  head.append(tabs);
  if (ui.tab === SETTINGS_TAB) return head;

  const search = el(doc, "input", "search");
  search.setAttribute("type", "search");
  search.setAttribute("placeholder", "Search items, stations, reasons");
  search.setAttribute("aria-label", "Search");
  search.value = ui.query;
  search.oninput = () => on.query(search.value);
  head.append(search);
  return head;
}

/**
 * System, then place: two dropdowns over the list. Changing system opens the place there the player
 * stands at, else the one something last happened at. A search keeps only the places with a match.
 */
function pickers(doc, systems, shown, here, on) {
  const row = el(doc, "div", "pickers");
  const current = systems.find((s) => s.places.some((p) => p.id === shown)) ?? systems[0];

  const system = el(doc, "select", "picker picker-system");
  system.setAttribute("aria-label", "System");
  for (const s of systems) {
    const option = el(doc, "option", "", s.name);
    option.value = s.name;
    system.append(option);
  }
  system.value = current.name;
  system.onchange = () => {
    const picked = systems.find((s) => s.name === system.value);
    if (picked) on.place(choosePlace([picked], null, here));
  };

  const place = el(doc, "select", "picker picker-place");
  place.setAttribute("aria-label", "Place");
  for (const p of current.places) {
    const option = el(doc, "option", "", `${p.name} (${p.count})${p.id === here ? " · you are here" : ""}`);
    option.value = p.id;
    place.append(option);
  }
  place.value = shown;
  place.onchange = () => on.place(place.value);

  row.append(system, place);
  return row;
}

function listPane(doc, data, all, list, ui, on) {
  const pane = el(doc, "main", "list");
  if (ui.tab === "ships") pane.append(el(doc, "p", "note", SHIPS_NOTE));
  if (ui.tab === "dropped") pane.append(el(doc, "p", "note", DROPPED_NOTE));
  if (ui.tab === "deaths") pane.append(el(doc, "p", "note", DEATHS_NOTE));

  if (list.length === 0) {
    const inTab = all.filter((e) => e.tab === ui.tab).length;
    pane.append(el(doc, "p", "empty", inTab === 0 ? emptyTab(ui.tab) : nothingMatches(data, ui)));
    return pane;
  }

  const stations = new Map((data.systems ?? []).flatMap((s) => s.stations ?? []).map((s) => [s.id, s]));
  const ships = new Map((data.ships ?? []).map((s) => [s.id, s]));
  let history = false;
  for (const place of byPlace(list)) {
    const ship = ui.tab === "ships" ? ships.get(place.placeId) : null;
    // Replaced ships come after the ones in service, under a heading of their own.
    if (ship?.replacedAt && !history) {
      history = true;
      pane.append(el(doc, "h2", "history", "History"), el(doc, "p", "note", HISTORY_NOTE));
    }
    pane.append(placeBlock(doc, place, ui.tab === "locations" ? stations.get(place.placeId) : null, ship, ui, on));
  }
  return pane;
}

function nothingMatches(data, ui) {
  if ((ui.query ?? "").trim() !== "") return "Nothing matches this search.";
  const category = (data.categories ?? []).find((c) => c.id === ui.category);
  return `Nothing${ui.bought ? " bought" : ""}${category ? ` in ${category.label}` : ""} here.`;
}

function placeBlock(doc, place, station, ship, ui, on) {
  const block = el(doc, "section", "place");
  // A station is already named by the place picker; ships, drops and deaths are named here.
  if (!station) block.append(el(doc, "h3", "place-name", place.placeName));
  if (ship?.replacedAt) block.append(el(doc, "p", "coverage", `Replaced — last seen ${formatTime(ship.replacedAt)}`));
  else if (ship?.retrievedAt) {
    const at = ship.retrievedAtPlace ? `at ${ship.retrievedAtPlace}, ` : "";
    block.append(el(doc, "p", "coverage", `Last retrieved ${at}${formatTime(ship.retrievedAt)}`));
  }
  // A station the game's text has not named yet is shown by its id, which is all there is to go by.
  if (station && !station.resolved) block.append(el(doc, "p", "place-id", `Not named by the game yet: id ${place.placeId}`));
  if (station?.coverage) block.append(el(doc, "p", "coverage", coverageText(station.coverage)));

  const rows = el(doc, "ul", "items");
  for (const entry of place.entries) rows.append(itemRow(doc, entry, ui, on));
  block.append(rows);
  return block;
}

function itemRow(doc, entry, ui, on) {
  const { item } = entry;
  const row = el(doc, "li", entry.id === ui.selected ? "item item-on" : "item");
  const button = el(doc, "button", "item-button");
  button.setAttribute("type", "button");
  button.onclick = () => on.select(entry.id === ui.selected ? null : entry.id);
  button.append(el(doc, "span", "item-name", item.name));
  // How the item came to the player, as a tag beside its name: a bought magazine is still a weapon.
  if (item.bought) {
    const tag = el(doc, "span", "tag tag-bought", "bought");
    tag.setAttribute("title", purchaseText(item.purchase));
    button.append(tag);
  }
  button.append(el(doc, "span", "item-qty", item.quantity > 1 ? `×${item.quantity}` : ""));
  row.append(button);
  return row;
}

function emptyTab(tab) {
  switch (tab) {
    case "ships": return "Nothing is recorded in a ship's storage.";
    case "dropped": return "Nothing is recorded as left on the ground.";
    case "deaths": return "Nothing lost. When you die and leave a body, what was in your backpack and armour is listed here.";
    default: return "No items are recorded at any station yet.";
  }
}

function coverageText(c) {
  const seen = `Last visit ${formatTime(c.at)}: ${c.pagesSeen}/${c.pages || "?"} pages, ${c.observedItems} items on screen`;
  if (c.complete) return `${seen}; matches the log's total of ${c.freightTotal}.`;
  return c.freightTotal == null ? `${seen}.` : `${seen}; the log's total is ${c.freightTotal}.`;
}

function detailPane(doc, entry, categories, on) {
  const { item } = entry;
  const pane = el(doc, "aside", "detail");

  const close = el(doc, "button", "close", "Close");
  close.setAttribute("type", "button");
  close.onclick = () => on.select(null);
  pane.append(close, el(doc, "h2", "detail-name", item.name), stateBadge(doc, item.state));
  pane.append(el(doc, "p", "reason", item.reason));

  const facts = el(doc, "dl", "facts");
  const fact = (label, value) => {
    if (value === null || value === undefined || value === "") return;
    facts.append(el(doc, "dt", "", label), el(doc, "dd", "", value));
  };
  fact("Quantity", item.quantity);
  fact("Where", item.where);
  fact("Last seen on screen", item.seenAt ? formatTime(item.seenAt) : "never");
  fact("Last logged move", item.lastMove ? `${item.lastMoveType}, ${formatTime(item.lastMove)}` : item.lastMoveType);
  if (item.bought) fact("Bought", purchaseText(item.purchase));
  fact("Category", (categories ?? []).find((c) => c.id === item.category)?.label);
  fact("Class", item.itemClass);
  pane.append(facts);

  if (item.caveats?.length) {
    const caveats = el(doc, "ul", "caveats");
    for (const c of item.caveats) caveats.append(el(doc, "li", "", c));
    pane.append(el(doc, "h3", "", "Caveats"), caveats);
  }

  pane.append(el(doc, "h3", "", "Movements"));
  if (!item.history?.length) {
    pane.append(el(doc, "p", "empty", "No logged movements to show."));
  } else {
    const moves = el(doc, "ol", "moves");
    for (const m of item.history) {
      const amount = m.amount > 1 ? ` ×${m.amount}` : "";
      const failed = m.result && m.result !== "succeed" ? ` (${m.result})` : "";
      moves.append(el(doc, "li", "", `${formatTime(m.at)} · ${m.type}${amount}: ${m.from} → ${m.to}${failed}`));
    }
    pane.append(moves);
  }
  return pane;
}
