// The pure parts of the Item Tracker view: what the data document means, and what a filter keeps.
// No DOM here, so the rules run under node:test.

export const STATES = ["verified", "deduced", "stale", "conflict"];

export const TABS = [
  { id: "locations", label: "Locations" },
  { id: "ships", label: "Ships" },
  { id: "dropped", label: "Dropped" },
  { id: "deaths", label: "Lost at death" },
];

/** How long after a character reset the page still tells the player about it, as the standalone tracker did. */
export const RESET_NOTICE_DAYS = 30;

const STATE_LABELS = {
  verified: "✓ Verified",
  deduced: "Deduced",
  stale: "Stale",
  conflict: "⚠ Conflict",
};

const STATE_HELP = {
  verified: "Seen on screen at its place since its last logged move.",
  deduced: "Known from the logs only.",
  stale: "A game update changed things since it was last verified or moved.",
  conflict: "The screen and the ledger disagree on how many there are.",
};

export function stateLabel(state) {
  return STATE_LABELS[state] ?? String(state);
}

export function stateHelp(state) {
  return STATE_HELP[state] ?? "";
}

/** "2026-10-28T19:28:26Z" -> "2026-10-28 19:28 UTC"; anything else comes back as given. */
export function formatTime(iso) {
  const m = /^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2})/.exec(iso ?? "");
  return m ? `${m[1]} ${m[2]} UTC` : (iso ?? "");
}

/**
 * Every item of the document as one flat entry with the place it sits at, so the tabs, the filter and
 * the detail panel all work from the same list. `id` is stable across updates of the document.
 */
export function entries(data) {
  const out = [];
  const seen = new Map();
  const add = (tab, placeId, placeName, group, item) => {
    const base = [tab, placeId, item.itemClass ?? item.name, item.where ?? ""].join("|");
    const n = seen.get(base) ?? 0;
    seen.set(base, n + 1);
    out.push({ id: `${base}|${n}`, tab, placeId, placeName, group, item });
  };

  for (const system of data?.systems ?? []) {
    for (const station of system.stations ?? []) {
      for (const item of station.items ?? []) add("locations", station.id, station.name, system.name, item);
    }
  }
  for (const ship of data?.ships ?? []) {
    for (const item of ship.items ?? []) add("ships", ship.id, ship.name, "", item);
  }
  for (const drop of data?.dropped ?? []) {
    for (const item of drop.items ?? []) add("dropped", drop.id, drop.place, "", item);
  }
  for (const death of data?.deaths ?? []) {
    for (const item of death.items ?? []) add("deaths", death.id, deathTitle(death), "", item);
  }
  return out;
}

/** "Died at Area18 · 2026-11-21 19:53 UTC": a death is told by where and when, as each leaves its own body. */
export function deathTitle(death) {
  return death.at ? `Died at ${death.place} · ${formatTime(death.at)}` : `Died at ${death.place}`;
}

/** True when every word of the query is somewhere in the entry's name, place, class, location or reason. */
export function matches(entry, query) {
  const words = (query ?? "").toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) return true;
  const { item } = entry;
  const haystack = [item.name, item.itemClass, entry.placeName, entry.placeId, item.where, item.reason]
    .filter(Boolean)
    .join(" ")
    .toLowerCase();
  return words.every((w) => haystack.includes(w));
}

/** True when the entry passes the quick filters: its category, and bought when only bought items are asked for. */
export function passesFilters(entry, ui) {
  if (ui.category && entry.item.category !== ui.category) return false;
  return !ui.bought || entry.item.bought === true;
}

/** The entries of one tab that pass the search, before the quick filters. */
export function searched(all, ui) {
  return all.filter((e) => e.tab === ui.tab && matches(e, ui.query));
}

/** The entries of one tab that pass the search and the quick filters. */
export function visible(all, ui) {
  return searched(all, ui).filter((e) => passesFilters(e, ui));
}

/**
 * The quick filters to offer over a list, each with its units: every category with something in it,
 * and Bought once something was. Each counts what the list would hold were it chosen, with the other
 * filter as it stands: with Bought on, Weapons counts the bought weapons. One already chosen stays
 * offered, at 0, so it can be turned off.
 */
export function quickFilters(data, list, ui) {
  const units = new Map();
  let bought = 0;
  for (const { item } of list) {
    const n = item.quantity ?? 1;
    if (!ui.bought || item.bought === true) units.set(item.category, (units.get(item.category) ?? 0) + n);
    if (item.bought && (!ui.category || item.category === ui.category)) bought += n;
  }
  const categories = (data?.categories ?? [])
    .map((c) => ({ id: c.id, label: c.label, count: units.get(c.id) ?? 0 }))
    .filter((c) => c.count > 0 || c.id === ui.category);
  return { categories, bought: bought > 0 || ui.bought ? bought : null };
}

/** Entries grouped by place, in the order they first appear. */
export function byPlace(list) {
  const groups = new Map();
  for (const e of list) {
    if (!groups.has(e.placeId)) groups.set(e.placeId, { placeId: e.placeId, placeName: e.placeName, group: e.group, entries: [] });
    groups.get(e.placeId).entries.push(e);
  }
  return [...groups.values()];
}

/** True when the search or a quick filter narrows what is shown. */
export function filtering(ui) {
  return (ui.query ?? "").trim() !== "" || Boolean(ui.category) || Boolean(ui.bought);
}

/**
 * "Bought 31× at SCShop_LiveFire_Truckstop02-001 on 2026-11-22 12:50 UTC for 9,083 aUEC, delivered
 * to …": the newest purchase of the item's kind. The log does not always give the price; then it is
 * left out rather than shown as free.
 */
export function purchaseText(p) {
  if (!p) return "Bought at a shop kiosk";
  const price = typeof p.price === "number" ? ` for ${Math.round(p.price).toLocaleString("en-US")} aUEC` : "";
  const place = p.place ? `, delivered to ${p.place}` : "";
  const more = p.count > 1 ? ` (${p.count} purchases in all)` : "";
  return `Bought ${p.quantity}× at ${p.shop} on ${formatTime(p.at)}${price}${place}${more}`;
}

/**
 * The newest character reset, while it is still news and the player has not closed it: within
 * RESET_NOTICE_DAYS of the document, so a first read of months of logs does not open on an old one.
 */
export function unreadReset(data, dismissed) {
  const reset = data?.resets?.[0];
  if (!reset || reset.at === dismissed) return null;
  const age = Date.parse(data.builtAt) - Date.parse(reset.at);
  return Number.isFinite(age) && age < RESET_NOTICE_DAYS * 86400000 ? reset : null;
}

/**
 * The places of the Locations tab, by system, as the pickers offer them. Unfiltered, every station is
 * listed with its units; searching, only the stations with a match are, each with the units that matched.
 */
export function placeTree(data, list, isFiltering) {
  const matched = new Map();
  for (const e of list) {
    if (e.tab !== "locations") continue;
    if (!matched.has(e.placeId)) matched.set(e.placeId, []);
    matched.get(e.placeId).push(e);
  }

  const systems = [];
  for (const system of data?.systems ?? []) {
    const places = [];
    for (const station of system.stations ?? []) {
      const hits = matched.get(station.id) ?? [];
      if (isFiltering && hits.length === 0) continue;
      const counts = isFiltering ? tally(hits) : { ...tally([]), ...station.counts };
      places.push({
        id: station.id,
        name: station.name,
        system: system.name,
        lastActivity: station.lastActivity ?? null,
        count: STATES.reduce((n, s) => n + (counts[s] ?? 0), 0),
      });
    }
    if (places.length) systems.push({ name: system.name, places });
  }
  return systems;
}

/**
 * The place to show: the one picked, while it is still listed; else where the player stands; else the
 * place something last happened at; else the first. Null when nothing is listed.
 */
export function choosePlace(systems, picked, here) {
  const places = systems.flatMap((s) => s.places);
  const listed = (id) => id != null && places.some((p) => p.id === id);
  if (listed(picked)) return picked;
  if (listed(here)) return here;
  const dated = places.filter((p) => p.lastActivity);
  if (dated.length) return dated.reduce((a, b) => (b.lastActivity > a.lastActivity ? b : a)).id;
  return places[0]?.id ?? null;
}

/** Units per state over a list, counting a stack's quantity. */
export function tally(list) {
  const t = { verified: 0, deduced: 0, stale: 0, conflict: 0 };
  for (const { item } of list) if (item.state in t) t[item.state] += item.quantity ?? 1;
  return t;
}
