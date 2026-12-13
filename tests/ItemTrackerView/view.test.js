// Tests of the Item Tracker's read-only view (src/ItemTrackerPlugin/view), on node:test with no
// dependencies. The DOM is a minimal fake whose nodes take text only through `textContent`: there is no
// innerHTML to set, which is the property that keeps a hostile item name from becoming markup.

import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";

import { createView } from "../../src/ItemTrackerPlugin/view/main.js";
import {
  choosePlace, entries, matches, placeTree, purchaseText, quickFilters, unreadReset, visible,
} from "../../src/ItemTrackerPlugin/view/model.js";

const data = JSON.parse(readFileSync(new URL("./fixtures/view-data.json", import.meta.url), "utf8"));

class FakeNode {
  constructor(tag) {
    this.tag = tag;
    this.textContent = "";
    this.className = "";
    this.value = "";
    this.children = [];
    this.attributes = {};
  }

  append(...nodes) {
    this.children.push(...nodes);
  }

  replaceChildren(...nodes) {
    this.children = nodes;
  }

  setAttribute(name, value) {
    this.attributes[name] = String(value);
  }

  get classList() {
    return { contains: (c) => this.className.split(" ").includes(c) };
  }

  querySelector(selector) {
    return all(this).find((n) => n !== this && n.classList.contains(selector.replace(/^\./, ""))) ?? null;
  }

  focus() {
    fakeDoc.activeElement = this;
  }

  setSelectionRange(start) {
    this.selectionStart = start;
  }
}

const fakeDoc = { createElement: (tag) => new FakeNode(tag), activeElement: null };

function all(node) {
  return [node, ...node.children.flatMap(all)];
}

function texts(node) {
  return all(node).map((n) => n.textContent).filter((t) => t !== "");
}

function pageText(root) {
  return texts(root).join("\n");
}

function open(doc = data, memory) {
  const root = new FakeNode("div");
  const view = createView(root, fakeDoc, memory);
  view.receive(doc);
  return { root, view };
}

function click(root, label) {
  const button = all(root).find((n) => n.tag === "button" && n.textContent === label);
  assert.ok(button, `no button "${label}"`);
  button.onclick();
}

function type(root, value) {
  const box = all(root).find((n) => n.tag === "input");
  box.value = value;
  box.oninput();
}

function byClass(root, className) {
  return all(root).filter((n) => n.className === className).map((n) => n.textContent);
}

function picker(root, label) {
  const select = all(root).find((n) => n.tag === "select" && n.attributes["aria-label"] === label);
  assert.ok(select, `no ${label} picker`);
  return select;
}

function options(root, label) {
  return picker(root, label).children.map((o) => o.textContent);
}

/** The text of the option a picker has selected. */
function chosen(root, label) {
  const select = picker(root, label);
  return select.children.find((o) => o.value === select.value)?.textContent;
}

/** Chooses the option whose text starts with `text`, as a user picking it from the dropdown. */
function choose(root, label, text) {
  const select = picker(root, label);
  const option = select.children.find((o) => o.textContent.startsWith(text));
  assert.ok(option, `no ${label} option "${text}"`);
  select.value = option.value;
  select.onchange();
}

function itemNames(root) {
  return all(root).filter((n) => n.className === "item-name").map((n) => n.textContent);
}

function openItem(root, name) {
  const button = all(root).find(
    (n) => n.className === "item-button" && n.children.some((c) => c.className === "item-name" && c.textContent === name),
  );
  assert.ok(button, `no item "${name}"`);
  button.onclick();
}

function detail(root) {
  const pane = all(root).find((n) => n.tag === "aside");
  assert.ok(pane, "no detail pane");
  return pane;
}

function memoryOf(kept = null) {
  const memory = { kept, load: () => memory.kept, save: (next) => { memory.kept = structuredClone(next); } };
  return memory;
}

const KEEGER = "Keeger — Nyx Social (5) · you are here";

test("an item's state shows in its detail, with its label, and nowhere in the list", () => {
  const { root } = open();
  assert.equal(all(root).filter((n) => n.className.startsWith("badge ")).length, 0);

  const seen = new Map();
  const note = () => {
    const badge = all(detail(root)).find((n) => n.className.startsWith("badge "));
    seen.set(badge.className, badge.textContent);
  };
  for (const name of ["CF-227 Badger Repeater", "CRUZ Dark", "Aztalan Arms"]) {
    openItem(root, name);
    note();
  }
  choose(root, "System", "Unknown system");
  openItem(root, "Paint <b>Star</b> Runner");
  note();

  assert.deepEqual(Object.fromEntries(seen), {
    "badge badge-verified": "✓ Verified",
    "badge badge-conflict": "⚠ Conflict",
    "badge badge-deduced": "Deduced",
    "badge badge-stale": "Stale",
  });
});

test("the header carries no state counts and no state filter: its quick filters are categories and Bought", () => {
  const { root } = open();
  const classes = all(root).map((n) => n.className);

  assert.ok(!classes.some((c) => /\b(pill|tally|summary|state-filter)\b/.test(c)), classes.join(" "));
  const chips = all(root).filter((n) => n.tag === "button" && n.className.startsWith("chip")).map((n) => n.textContent);
  assert.deepEqual(chips, ["All", "Weapons", "Consumables", "Ship parts", "Other", "Bought"]);
});

test("locations pick a system, then a place, and show that one station's items", () => {
  const { root } = open();
  const page = pageText(root);

  assert.deepEqual(options(root, "System"), ["Nyx", "Unknown system"]);
  assert.equal(chosen(root, "System"), "Nyx");
  assert.deepEqual(options(root, "Place"), [KEEGER, "Levski (1)"]);
  assert.equal(chosen(root, "Place"), KEEGER);
  assert.deepEqual(itemNames(root), ["CF-227 Badger Repeater", "CRUZ Dark", "Aztalan Arms", "M4A Cannon Defense Division"]);
  assert.ok(page.includes("×5"));
  assert.ok(page.includes("Last visit 2026-10-28 19:28 UTC: 3/5 pages, 17 items on screen; the log's total is 40."));
});

test("changing system opens a place there", () => {
  const { root } = open();
  choose(root, "System", "Unknown system");

  assert.deepEqual(options(root, "Place"), ["location 999000111 (1)"]);
  assert.deepEqual(itemNames(root), ["Paint <b>Star</b> Runner"]);

  choose(root, "System", "Nyx");
  assert.equal(chosen(root, "Place"), KEEGER);
});

test("a station the game has not named yet says so, with its id", () => {
  const { root } = open();
  choose(root, "System", "Unknown system");

  assert.ok(pageText(root).includes("Not named by the game yet: id 999000111"));
  choose(root, "System", "Nyx");
  assert.ok(!pageText(root).includes("Not named by the game yet"));
});

test("picking a place shows its items alone and closes the open item", () => {
  const { root } = open();
  openItem(root, "CRUZ Dark");

  choose(root, "Place", "Levski");

  assert.equal(chosen(root, "Place"), "Levski (1)");
  assert.deepEqual(itemNames(root), ["Pembroke Helmet"]);
  assert.equal(all(root).filter((n) => n.tag === "aside").length, 0);
});

test("ships and drops have no place pickers", () => {
  const { root } = open();
  click(root, "Ships");
  assert.equal(all(root).filter((n) => n.tag === "select").length, 0);
  click(root, "Dropped");
  assert.equal(all(root).filter((n) => n.tag === "select").length, 0);
});

test("search matches the name, the station and the reason, every word", () => {
  const { root } = open();

  type(root, "badger");
  assert.deepEqual(itemNames(root), ["CF-227 Badger Repeater"]);

  type(root, "keeger kiosk origin unknown");
  assert.deepEqual(itemNames(root), ["M4A Cannon Defense Division"]);

  type(root, "999000111");
  assert.deepEqual(itemNames(root), ["Paint <b>Star</b> Runner"]);

  type(root, "BADGER repeater");
  assert.equal(itemNames(root).length, 1);
});

test("a search keeps only the places with a match, each with the units that matched", () => {
  const { root } = open();

  type(root, "helmet");
  assert.deepEqual(options(root, "System"), ["Nyx"]);
  assert.deepEqual(options(root, "Place"), ["Levski (1)"]);
  assert.deepEqual(itemNames(root), ["Pembroke Helmet"]);

  type(root, "cruz");
  assert.deepEqual(options(root, "Place"), [KEEGER]);
});

test("the picked place comes back once the search that hid it is cleared", () => {
  const { root } = open();
  choose(root, "Place", "Levski");

  type(root, "cruz");
  assert.equal(chosen(root, "Place"), KEEGER);

  type(root, "");
  assert.equal(chosen(root, "Place"), "Levski (1)");
});

test("an open item a search moves off the list closes its detail", () => {
  const { root } = open();
  openItem(root, "CRUZ Dark");

  type(root, "helmet");
  assert.equal(all(root).filter((n) => n.tag === "aside").length, 0);
});

test("a search that matches nothing says so", () => {
  const { root } = open();
  type(root, "no such thing");

  assert.ok(pageText(root).includes("Nothing matches this search."));
  assert.deepEqual(itemNames(root), []);
});

test("before the first document it says it is waiting", () => {
  const root = new FakeNode("div");
  const view = createView(root, fakeDoc);
  view.draw();

  assert.ok(pageText(root).includes("Waiting for the tracker's first read of your logs."));
  assert.equal(all(root).filter((n) => n.tag === "select").length, 0);
});

test("a name that looks like markup is shown as text and builds no element", () => {
  const { root } = open();
  const hostile = "Paint <b>Star</b> Runner";
  choose(root, "System", "Unknown system");

  assert.ok(itemNames(root).includes(hostile));
  assert.equal(all(root).filter((n) => n.tag === "b").length, 0);
});

test("nothing on an item tab can change the ledger: no edit control, only search and navigation", () => {
  const { root } = open();
  openItem(root, "CRUZ Dark");

  const tags = new Set(all(root).map((n) => n.tag));
  for (const forbidden of ["textarea", "form", "a", "iframe", "script"]) assert.ok(!tags.has(forbidden), forbidden);

  const inputs = all(root).filter((n) => n.tag === "input");
  assert.equal(inputs.length, 1);
  assert.equal(inputs[0].attributes.type, "search");
  assert.deepEqual(all(root).filter((n) => n.tag === "select").map((n) => n.attributes["aria-label"]), ["System", "Place"]);

  const labels = all(root)
    .filter((n) => n.tag === "button" && n.className !== "item-button" && !n.className.startsWith("chip"))
    .map((n) => n.textContent);
  assert.deepEqual(labels, ["Locations", "Ships", "Dropped", "Lost at death", "Settings", "Close"]);
  const everyButton = all(root).filter((n) => n.tag === "button").map((n) => texts(n).join(" "));
  for (const word of ["Edit", "Rename", "Adjust", "Delete", "Save", "Add", "Confirm", "Correct"]) {
    assert.ok(!everyButton.some((l) => l.includes(word)), word);
  }
});

test("the view opens on where the player stands and says so", () => {
  const { root } = open();

  assert.equal(chosen(root, "Place"), KEEGER);
  assert.equal(options(root, "Place").filter((o) => o.includes("you are here")).length, 1);
});

test("with no position, the view opens on the place something last happened at", () => {
  const elsewhere = structuredClone(data);
  elsewhere.here = "somewhere-in-space";
  elsewhere.systems[0].stations[1].lastActivity = "2026-10-29T08:00:00Z";
  const { root } = open(elsewhere);

  assert.equal(chosen(root, "Place"), "Levski (1)");
  assert.ok(!options(root, "Place").some((o) => o.includes("you are here")));
});

test("the dropdown in use keeps the focus through the redraw it causes, and a new document", () => {
  const { root, view } = open();
  picker(root, "Place").focus();

  choose(root, "Place", "Levski");
  assert.equal(fakeDoc.activeElement, picker(root, "Place"));

  view.receive(structuredClone(data));
  assert.equal(fakeDoc.activeElement, picker(root, "Place"));

  picker(root, "System").focus();
  choose(root, "System", "Unknown system");
  assert.equal(fakeDoc.activeElement, picker(root, "System"));
  fakeDoc.activeElement = null;
});

test("a new document leaves the focus alone when nothing on the page had it", () => {
  fakeDoc.activeElement = null;
  const { view } = open();
  view.receive(structuredClone(data));

  assert.equal(fakeDoc.activeElement, null);
});

test("changing to the system the player is in opens where the player stands, not the newest place", () => {
  const busy = structuredClone(data);
  busy.systems[0].stations[1].lastActivity = "2026-10-29T08:00:00Z";
  const { root } = open(busy);
  choose(root, "System", "Unknown system");

  choose(root, "System", "Nyx");
  assert.equal(chosen(root, "Place"), KEEGER);
});

test("a single system still has its System dropdown, with that one system", () => {
  const nyxOnly = structuredClone(data);
  nyxOnly.systems = nyxOnly.systems.slice(0, 1);
  const { root } = open(nyxOnly);

  assert.deepEqual(options(root, "System"), ["Nyx"]);
  assert.deepEqual(options(root, "Place"), [KEEGER, "Levski (1)"]);
});

test("kept state from the earlier place list (folded systems) is ignored", () => {
  const memory = memoryOf({ place: "141810852", collapsed: ["Nyx"] });
  const { root } = open(data, memory);

  assert.equal(chosen(root, "Place"), "Levski (1)");
  choose(root, "Place", "Keeger");
  assert.deepEqual(memory.kept, { place: "3058615591" });
});

test("the picked place is kept for the next opening", () => {
  const memory = memoryOf();
  choose(open(data, memory).root, "Place", "Levski");

  assert.deepEqual(memory.kept, { place: "141810852" });
  assert.equal(chosen(open(data, memory).root, "Place"), "Levski (1)");
});

// Inside OCRX the page cannot keep anything itself: the plugin keeps it and sends it back after the page
// has drawn, as { type: "ocrx:view-memory", data }.
test("what the plugin kept arrives after the first draw and fills only what this opening has not chosen", () => {
  const { root, view } = open(data);
  assert.equal(chosen(root, "Place"), KEEGER);

  view.receive({ type: "ocrx:view-memory", data: { place: "141810852", resetSeen: null } });
  assert.equal(chosen(root, "Place"), "Levski (1)");

  view.receive({ type: "ocrx:view-memory", data: { place: "3058615591", resetSeen: null } });
  assert.equal(chosen(root, "Place"), "Levski (1)", "a place already shown is not taken away");

  for (const kept of [null, "garbage", { place: 42 }]) view.receive({ type: "ocrx:view-memory", data: kept });
  assert.equal(chosen(root, "Place"), "Levski (1)");
});

test("a reset notice the plugin says was closed stays closed", () => {
  const recent = structuredClone(data);
  recent.resets[0].at = "2026-10-25T18:30:00Z";
  const { root, view } = open(recent);
  assert.ok(pageText(root).includes("Character reset"));

  view.receive({ type: "ocrx:view-memory", data: { place: null, resetSeen: "2026-10-25T18:30:00Z" } });
  assert.ok(!pageText(root).includes("Character reset"));
});

test("a kept place that is gone, or kept state that is not the view's, falls back to where the player is", () => {
  for (const kept of [{ place: "gone" }, { place: 42 }, "garbage", 5, []]) {
    assert.equal(chosen(open(data, memoryOf(kept)).root, "Place"), KEEGER, JSON.stringify(kept));
  }
});

test("ships in service come first; a replaced one is kept under History with when it was last seen", () => {
  const { root } = open();
  click(root, "Ships");
  const page = pageText(root);

  assert.ok(page.includes("tied to it by the ids the game gives them"));
  assert.deepEqual(itemNames(root), ["Medical Pen", "Arclight Pistol"]);
  assert.ok(page.includes("Last retrieved at Area18 — ArcCorp (Stanton), 2026-10-12 14:00 UTC"));
  assert.ok(page.indexOf("Medical Pen") < page.indexOf("History"));
  assert.ok(page.indexOf("History") < page.indexOf("Arclight Pistol"));
  assert.ok(page.includes("Replaced — last seen 2026-10-02 21:15 UTC"));
  assert.ok(page.includes("What was in their lockers is gone"));
});

test("dropped items are listed as search leads, pooled under the place they fell in", () => {
  const { root } = open();
  click(root, "Dropped");
  const page = pageText(root);

  assert.deepEqual(itemNames(root), ["Gold Bar"]);
  assert.ok(page.includes("×2"));
  assert.ok(page.includes("Area18 — ArcCorp (Stanton)"));
  assert.ok(page.includes("search leads"));
  assert.ok(page.includes("the game logs no drop for them"));
});

test("lost at death lists what each death cost, pooled, under where and when it happened", () => {
  const { root } = open();
  click(root, "Lost at death");
  const page = pageText(root);

  assert.ok(page.includes("Died at Area18 — ArcCorp (Stanton) · 2026-11-21 19:53 UTC"));
  assert.deepEqual(itemNames(root), ["Multi-Tool", "P4-AR Magazine"]);
  assert.ok(page.includes("×4"));
  assert.ok(page.includes("The gear you wore comes back when you respawn"));
  openItem(root, "Multi-Tool");
  assert.ok(pageText(detail(root)).includes("lost unless you loot it back"));
});

test("a category filter narrows the list and the places on offer, and turns off again", () => {
  const { root } = open();
  click(root, "Weapons");

  assert.deepEqual(itemNames(root), ["Aztalan Arms"]);
  assert.deepEqual(options(root, "Place"), ["Keeger — Nyx Social (1) · you are here"]);
  assert.equal(picker(root, "System").children.length, 1);

  click(root, "Weapons");
  assert.equal(itemNames(root).length, 4);
  assert.deepEqual(options(root, "Place"), [KEEGER, "Levski (1)"]);
});

test("the filters count the units at the place on show, and the chosen one holds across tabs", () => {
  const { root } = open();
  const counts = () => Object.fromEntries(all(root)
    .filter((n) => n.tag === "button" && n.className.startsWith("chip") && n.children.length)
    .map((n) => [n.textContent, n.children[0].textContent]));

  assert.deepEqual(counts(), { Weapons: "1", Consumables: "5", "Ship parts": "1", Other: "1", Bought: "6" });
  click(root, "Weapons");
  click(root, "Ships");
  assert.deepEqual(itemNames(root), ["Arclight Pistol"]);
  assert.deepEqual(counts(), { Weapons: "1", Consumables: "3" });
});

test("each filter counts what choosing it would show, with the other filter as it stands", () => {
  const list = entries(data).filter((e) => e.tab === "locations" && e.placeId === "3058615591");
  const counts = (ui) => Object.fromEntries(quickFilters(data, list, ui).categories.map((c) => [c.id, c.count]));

  assert.deepEqual(counts({ bought: true }), { weapons: 1, consumables: 5 });
  assert.equal(quickFilters(data, list, { category: "weapons" }).bought, 1);
  assert.equal(quickFilters(data, list, { category: "shipParts" }).bought, null);
});

test("a filter pressed from the keyboard keeps the focus through the redraw", () => {
  const { root } = open();
  const chip = (label) => all(root).find((n) => n.tag === "button" && n.textContent === label);
  chip("Weapons").focus();
  chip("Weapons").onclick();

  assert.equal(fakeDoc.activeElement, chip("Weapons"));
  assert.ok(fakeDoc.activeElement.className.includes("chip-on"));
});

test("Bought keeps only what was bought, and a filter that leaves nothing here says so", () => {
  const { root } = open();
  click(root, "Bought");
  assert.deepEqual(itemNames(root), ["CRUZ Dark", "Aztalan Arms"]);

  click(root, "Dropped");
  assert.deepEqual(itemNames(root), []);
  assert.ok(pageText(root).includes("Nothing bought here."));
  // The chosen filter stays on offer at 0, so it can be turned off.
  assert.ok(all(root).some((n) => n.tag === "button" && n.textContent === "Bought"));
});

test("a bought item carries a tag, and its detail says where, when and for how much", () => {
  const { root } = open();
  const tags = all(root).filter((n) => n.className === "tag tag-bought");
  assert.equal(tags.length, 2);

  openItem(root, "CRUZ Dark");
  const text = pageText(detail(root));
  assert.ok(text.includes(
    "Bought 5× at SCShop_Keeger_Bar-001 on 2026-10-20 17:12 UTC for 45 aUEC, delivered to Keeger — Nyx Social (Nyx) (2 purchases in all)"));
  assert.ok(text.includes("Consumables"));

  openItem(root, "Aztalan Arms");
  assert.ok(pageText(detail(root)).includes("Bought 1× at SCShop_Keeger_Arms-001 on 2026-10-20 17:20 UTC"));
  assert.ok(!pageText(detail(root)).includes("aUEC"));
});

test("a recent character reset is told once, until it is closed", () => {
  const recent = structuredClone(data);
  recent.resets[0].at = "2026-10-25T18:30:00Z";
  const memory = memoryOf();
  const { root } = open(recent, memory);
  const page = pageText(root);

  assert.ok(page.includes(
    "On 2026-10-25, with Star Citizen 4.3.2, you reset your character and chose Area18 — ArcCorp (Stanton) as your home location."));
  assert.ok(page.includes("cleared the 42 item(s) it knew about before the reset"));

  click(root, "OK");
  assert.ok(!pageText(root).includes("Character reset"));
  assert.equal(memory.kept.resetSeen, "2026-10-25T18:30:00Z");
  assert.ok(!pageText(open(recent, memory).root).includes("Character reset"));
});

test("an old character reset, or none, says nothing", () => {
  assert.ok(!pageText(open().root).includes("Character reset"));
  assert.equal(unreadReset({ builtAt: "2026-10-29T12:00:00Z", resets: [] }, null), null);
  const reset = { at: "2026-10-25T18:30:00Z" };
  assert.equal(unreadReset({ builtAt: "2026-10-29T12:00:00Z", resets: [reset] }, null), reset);
  assert.equal(unreadReset({ builtAt: "2026-10-29T12:00:00Z", resets: [reset] }, reset.at), null);
  assert.equal(unreadReset({ builtAt: "2026-12-29T12:00:00Z", resets: [reset] }, null), null);
});

test("the status line names the game the logs were last read in and their newest line", () => {
  const { root } = open();
  const foot = all(root).find((n) => n.tag === "footer");

  assert.deepEqual(texts(foot), ["Star Citizen 4.4.0", "Newest log line 2026-10-29 11:58 UTC"]);
  const bare = structuredClone(data);
  bare.game = null;
  assert.deepEqual(texts(all(open(bare).root).find((n) => n.tag === "footer")), ["Newest log line 2026-10-29 11:58 UTC"]);
});

test("a purchase reads without the price or the place the log did not give", () => {
  const p = { at: "2026-11-22T12:50:25Z", shop: "S", quantity: 31, price: 9083, place: null, count: 1 };
  assert.equal(purchaseText(p), "Bought 31× at S on 2026-11-22 12:50 UTC for 9,083 aUEC");
  assert.equal(purchaseText({ ...p, price: null, place: "Area18", count: 3 }), "Bought 31× at S on 2026-11-22 12:50 UTC, delivered to Area18 (3 purchases in all)");
  assert.equal(purchaseText(null), "Bought at a shop kiosk");
});

test("quick filters offer each category with units, and a chosen one even at none", () => {
  const list = entries(data).filter((e) => e.tab === "dropped");
  assert.deepEqual(quickFilters(data, list, {}), { categories: [{ id: "other", label: "Other", count: 2 }], bought: null });
  assert.deepEqual(quickFilters(data, list, { category: "armor", bought: true }).categories.map((c) => c.id), ["armor"]);
  assert.equal(quickFilters(data, list, { bought: true }).bought, 0);
  assert.equal(visible(entries(data), { tab: "locations", query: "", category: "armor" }).length, 1);
});

test("a document with nothing in a tab gives that tab its own empty message", () => {
  const empty = { schema: 1, counts: { verified: 0, deduced: 0, stale: 0, conflict: 0 }, systems: [], ships: [], dropped: [] };
  const { root } = open(empty);

  assert.ok(pageText(root).includes("No items are recorded at any station yet."));
  click(root, "Ships");
  assert.ok(pageText(root).includes("Nothing is recorded in a ship's storage."));
  click(root, "Dropped");
  assert.ok(pageText(root).includes("Nothing is recorded as left on the ground."));
  click(root, "Lost at death");
  assert.ok(pageText(root).includes("Nothing lost. When you die and leave a body"));
});

test("an item opens its detail: state and why, last seen, movements", () => {
  const { root } = open();
  assert.equal(all(root).filter((n) => n.tag === "aside").length, 0);

  openItem(root, "CF-227 Badger Repeater");
  const text = pageText(detail(root));

  assert.ok(text.includes("CF-227 Badger Repeater"));
  assert.ok(text.includes("✓ Verified"));
  assert.ok(text.includes("Seen at Keeger kiosk, 28 Oct 15:28, page 2"));
  assert.ok(text.includes("2026-10-28 19:28 UTC"));
  assert.ok(text.includes("Store, 2026-10-21 18:00 UTC"));
  assert.ok(text.includes("2026-10-21 18:00 UTC · Store: your character → Keeger — Nyx Social (Nyx)"));
});

test("an item never seen on screen says never, and one with no movements says so", () => {
  const { root } = open();
  openItem(root, "Aztalan Arms");
  assert.ok(pageText(detail(root)).includes("never"));

  openItem(root, "CRUZ Dark");
  const text = pageText(detail(root));
  assert.ok(text.includes("No logged movements to show."));
  assert.ok(text.includes("the game never confirmed the move that put it here"));
});

test("a screen-only item has no logged move to show", () => {
  const { root } = open();
  openItem(root, "M4A Cannon Defense Division");

  const text = pageText(detail(root));
  assert.ok(text.includes("Seen on screen"));
  assert.ok(text.includes("origin unknown"));
});

test("opening the same item again closes it, and so does Close and changing tab", () => {
  const { root } = open();

  openItem(root, "Aztalan Arms");
  openItem(root, "Aztalan Arms");
  assert.equal(all(root).filter((n) => n.tag === "aside").length, 0);

  openItem(root, "Aztalan Arms");
  click(root, "Close");
  assert.equal(all(root).filter((n) => n.tag === "aside").length, 0);

  openItem(root, "Aztalan Arms");
  click(root, "Ships");
  assert.equal(all(root).filter((n) => n.tag === "aside").length, 0);
});

test("an open item stays open when a new document arrives", () => {
  const { root, view } = open();
  openItem(root, "CRUZ Dark");

  view.receive({ type: "ocrx:view-data", data: structuredClone(data) });

  assert.ok(pageText(detail(root)).includes("Ledger says 5, kiosk showed 2"));
});

test("the window's wrapped message and a bare document are both taken", () => {
  const wrapped = new FakeNode("div");
  createView(wrapped, fakeDoc).receive({ type: "ocrx:view-data", data });
  const bare = new FakeNode("div");
  createView(bare, fakeDoc).receive(data);

  assert.deepEqual(itemNames(wrapped), itemNames(bare));
  assert.equal(itemNames(wrapped).length, 4);
});

test("a document the plugin has deleted (null) goes back to waiting", () => {
  const { root, view } = open();
  view.receive({ type: "ocrx:view-data", data: null });

  assert.ok(pageText(root).includes("Waiting for the tracker's first read"));
});

test("entry ids are stable across documents and distinct for identical items", () => {
  const twins = structuredClone(data);
  twins.systems[0].stations[0].items.push(structuredClone(twins.systems[0].stations[0].items[1]));

  const ids = entries(twins).map((e) => e.id);
  assert.equal(new Set(ids).size, ids.length);
  assert.deepEqual(entries(data).map((e) => e.id), entries(structuredClone(data)).map((e) => e.id));
});

test("matching ignores case and extra spaces, and an empty query matches everything", () => {
  const [first] = entries(data);

  assert.ok(matches(first, ""));
  assert.ok(matches(first, "   "));
  assert.ok(matches(first, "  KEEGER   badger "));
  assert.ok(!matches(first, "badger pistol"));
  assert.equal(visible(entries(data), { tab: "locations", query: "" }).length, 6);
});

test("a stray message leaves the page as it was", () => {
  const { root, view } = open();
  const before = pageText(root);

  view.receive("hello");
  view.receive({ type: "something-else" });
  view.receive({ unrelated: true });

  assert.equal(pageText(root), before);
});

test("choosing a place: picked, else here, else newest activity, else first, else none", () => {
  const places = (...ps) => [{ name: "S", places: ps }];
  const a = { id: "a", lastActivity: "2026-10-01T00:00:00Z" };
  const b = { id: "b", lastActivity: "2026-10-05T00:00:00Z" };
  const c = { id: "c", lastActivity: null };

  assert.equal(choosePlace(places(a, b, c), "c", "a"), "c");
  assert.equal(choosePlace(places(a, b, c), "x", "a"), "a");
  assert.equal(choosePlace(places(a, b, c), null, "x"), "b");
  assert.equal(choosePlace(places(c), null, null), "c");
  assert.equal(choosePlace([], "a", "a"), null);
  assert.deepEqual(placeTree({ systems: [] }, [], false), []);
});

// The Settings tab. Its requests go to the plugin through `send`; what it shows is what the plugin says
// is in effect, posted as { type: "ocrx:view-settings", data }.

const SETTINGS = {
  logDir: "E:\\Games\\StarCitizen\\LIVE",
  defaultLogDir: "C:\\Program Files\\Roberts Space Industries\\StarCitizen\\LIVE",
  inceptionDate: "2026-10-10",
  wiki: { items: "2026-12-01T08:30:00Z", places: null },
  rebuilding: false,
  rescanning: false,
  refreshing: false,
  logsNote: null,
  namesNote: null,
  lastReset: null,
  findingReset: false,
  resetSearchFailed: false,
};

function settingsMessage(change = {}) {
  return { type: "ocrx:view-settings", data: { ...SETTINGS, ...change } };
}

function openSettings({ settings = settingsMessage(), document = data } = {}) {
  const root = new FakeNode("div");
  const sent = [];
  const view = createView(root, fakeDoc, undefined, (message) => sent.push(message));
  // As main.js does on load: the tabs are there before anything arrives.
  view.draw();
  if (document) view.receive(document);
  if (settings) view.receive(settings);
  click(root, "Settings");
  return { root, view, sent };
}

function control(root, className) {
  const node = all(root).find((n) => n.classList.contains(className));
  assert.ok(node, `no ${className}`);
  return node;
}

function settingsButton(root, label) {
  const node = all(root).find((n) => n.tag === "button" && n.textContent === label);
  assert.ok(node, `no button "${label}"`);
  return node;
}

test("the Settings tab opens before the first read of the logs, and waits for the plugin's values", () => {
  const { root, view } = openSettings({ settings: null, document: null });
  assert.ok(pageText(root).includes("Waiting for the tracker to start."));
  assert.ok(!all(root).some((n) => n.classList.contains("search")), "no search on the Settings tab");

  view.receive(settingsMessage());
  assert.equal(control(root, "settings-logdir").value, SETTINGS.logDir);
  assert.equal(control(root, "settings-date").value, "2026-10-10");
  assert.equal(control(root, "settings-date").attributes.type, "date");
});

test("the Settings tab shows the values in effect and when the wiki names were downloaded", () => {
  const { root } = openSettings();
  const page = pageText(root);

  assert.ok(page.includes(`Blank finds it: ${SETTINGS.defaultLogDir}`));
  assert.ok(page.includes("Inception date"));
  assert.ok(page.includes("2026-12-01 08:30 UTC"));
  assert.ok(page.includes("never downloaded"));
  // The window settings went with Item Tracker 1.1's own window: the page shows inside OCRX, in its theme.
  assert.ok(!all(root).some((n) => n.classList.contains("settings-open") || n.classList.contains("settings-theme")));
});

test("Save and rebuild waits for an edit, then sends the log folder and the inception date", () => {
  const { root, sent } = openSettings();
  assert.equal(settingsButton(root, "Save and rebuild").disabled, true);

  const date = control(root, "settings-date");
  date.value = "2026-11-20";
  date.onchange();
  assert.equal(settingsButton(root, "Save and rebuild").disabled, false);
  assert.ok(pageText(root).includes("Not saved yet."));

  settingsButton(root, "Save and rebuild").onclick();
  assert.deepEqual(sent, [
    { type: "ocrx:command", command: "saveLogSource", request: sent[0].request, logDir: SETTINGS.logDir, inceptionDate: "2026-11-20" },
  ]);
});

test("Clear empties the inception date, to read the whole history", () => {
  const { root, sent } = openSettings();
  settingsButton(root, "Clear").onclick();
  settingsButton(root, "Save and rebuild").onclick();

  assert.equal(sent.at(-1).inceptionDate, "");
  assert.equal(settingsButton(root, "Clear").disabled, true);
});

test("Set to last patch reset puts the newest reset's day in the date, saved only by Save and rebuild", () => {
  const { root, sent } = openSettings({ settings: settingsMessage({ inceptionDate: "2026-12-09", lastReset: "2026-11-13" }) });
  const button = settingsButton(root, "Set to last patch reset (2026-11-13)");
  assert.equal(button.disabled, false);

  button.onclick();
  assert.equal(control(root, "settings-date").value, "2026-11-13");
  assert.equal(button.disabled, true, "the date is already the reset's");
  assert.ok(pageText(root).includes("Not saved yet."));
  assert.deepEqual(sent, []);

  settingsButton(root, "Save and rebuild").onclick();
  assert.equal(sent.at(-1).inceptionDate, "2026-11-13");
});

test("the last patch reset button says when it is still looking, could not read the logs, or found none", () => {
  const { root, view } = openSettings({ settings: settingsMessage({ findingReset: true }) });
  assert.equal(settingsButton(root, "Looking for the last patch reset…").disabled, true);

  view.receive(settingsMessage());
  assert.equal(settingsButton(root, "No patch reset in the logs").disabled, true);

  view.receive(settingsMessage({ resetSearchFailed: true }));
  assert.equal(settingsButton(root, "Could not read the logs for a patch reset").disabled, true);

  view.receive(settingsMessage({ findingReset: true, lastReset: "2026-11-13" }));
  assert.equal(settingsButton(root, "Set to last patch reset (2026-11-13)").disabled, false, "a search under way keeps the day known");

  view.receive(settingsMessage({ lastReset: SETTINGS.inceptionDate }));
  assert.equal(settingsButton(root, `Set to last patch reset (${SETTINGS.inceptionDate})`).disabled, true, "nothing to change");
});

test("an edit survives the plugin's updates until its rebuild ends, then follows the plugin again", () => {
  const { root, view, sent } = openSettings();
  const dir = control(root, "settings-logdir");
  dir.value = "D:\\SC\\LIVE";
  dir.oninput();

  view.receive(settingsMessage({ refreshing: true }));
  assert.equal(control(root, "settings-logdir").value, "D:\\SC\\LIVE", "an unrelated update keeps the edit");

  settingsButton(root, "Save and rebuild").onclick();
  view.receive(settingsMessage({ rebuilding: true }));
  assert.ok(pageText(root).includes("Rebuilding the ledger from the logs…"));
  assert.equal(settingsButton(root, "Save and rebuild").disabled, true);

  view.receive(settingsMessage({ logDir: "D:\\SC\\LIVE", logsNote: { text: "Saved. The ledger was rebuilt from the logs.", error: false }, savedRequest: sent.at(-1).request }));
  assert.ok(pageText(root).includes("Saved. The ledger was rebuilt from the logs."));
  assert.equal(settingsButton(root, "Save and rebuild").disabled, true, "nothing left to save");

  view.receive(settingsMessage({ logDir: "F:\\Other" }));
  assert.equal(control(root, "settings-logdir").value, "F:\\Other", "the panel's change shows once nothing is being edited");
});

test("a save the plugin refused keeps the edit to correct, with the reason", () => {
  const { root, view, sent } = openSettings();
  const dir = control(root, "settings-logdir");
  dir.value = "Z:\\nowhere";
  dir.oninput();
  settingsButton(root, "Save and rebuild").onclick();

  view.receive(settingsMessage({ rebuilding: true }));
  view.receive(settingsMessage({ logsNote: { text: "Nothing was saved: Log directory does not exist: Z:\\nowhere", error: true }, savedRequest: sent.at(-1).request }));

  assert.equal(control(root, "settings-logdir").value, "Z:\\nowhere");
  assert.equal(all(root).find((n) => n.className === "result result-error")?.textContent,
    "Nothing was saved: Log directory does not exist: Z:\\nowhere");
  assert.equal(settingsButton(root, "Save and rebuild").disabled, false);
});

test("the folder picker's answer fills the log folder without saving it", () => {
  const { root, view, sent } = openSettings();
  settingsButton(root, "Browse…").onclick();
  assert.deepEqual(sent, [{ type: "ocrx:command", command: "browseLogDir", logDir: SETTINGS.logDir }]);

  view.receive({ type: "ocrx:folder-picked", path: "G:\\StarCitizen\\PTU" });
  assert.equal(control(root, "settings-logdir").value, "G:\\StarCitizen\\PTU");
  assert.equal(sent.length, 1);
  assert.equal(settingsButton(root, "Save and rebuild").disabled, false);
});

test("the actions each send their request", () => {
  const { root, sent } = openSettings();
  settingsButton(root, "Refresh from wiki").onclick();
  settingsButton(root, "Rescan logs now").onclick();

  assert.deepEqual(sent.map((m) => [m.type, m.command]), [
    ["ocrx:command", "refreshWiki"],
    ["ocrx:command", "rescanLogs"],
  ]);
});

test("a running action shows it and cannot be asked for again", () => {
  const { root, view } = openSettings();
  view.receive(settingsMessage({ refreshing: true, rescanning: true }));

  assert.equal(settingsButton(root, "Downloading from the wiki…").disabled, true);
  assert.equal(settingsButton(root, "Reading the logs…").disabled, true);

  view.receive(settingsMessage({ namesNote: { text: "Could not download item names: offline.", error: true } }));
  assert.equal(settingsButton(root, "Refresh from wiki").disabled, false);
  assert.ok(pageText(root).includes("Could not download item names: offline."));
});

test("settings messages never touch the item tabs, and a malformed one is dropped", () => {
  const { root, view } = open();
  const before = pageText(root);

  view.receive(settingsMessage());
  view.receive({ type: "ocrx:view-settings", data: "nonsense" });
  view.receive({ type: "ocrx:folder-picked", path: 42 });

  assert.equal(pageText(root), before);
});

test("each save carries a number of its own, from a start no earlier page shares", () => {
  const first = openSettings();
  const second = openSettings();
  for (const { root } of [first, second]) {
    settingsButton(root, "Clear").onclick();
    settingsButton(root, "Save and rebuild").onclick();
  }

  assert.equal(typeof first.sent[0].request, "number");
  assert.ok(Number.isInteger(first.sent[0].request) && first.sent[0].request < 2 ** 31);
  assert.notEqual(first.sent[0].request, second.sent[0].request);
});

test("what is typed while a save rebuilds is newer than what was saved, and stays", () => {
  const { root, view, sent } = openSettings();
  const date = control(root, "settings-date");
  date.value = "2026-11-20";
  date.onchange();
  settingsButton(root, "Save and rebuild").onclick();
  view.receive(settingsMessage({ rebuilding: true }));

  const again = control(root, "settings-date");
  again.value = "2026-11-25";
  again.onchange();
  view.receive(settingsMessage({ inceptionDate: "2026-11-20", logsNote: { text: "Saved.", error: false }, savedRequest: sent.at(-1).request }));

  assert.equal(control(root, "settings-date").value, "2026-11-25");
  assert.equal(settingsButton(root, "Save and rebuild").disabled, false);
});

test("an update that is not the end of the save just sent leaves the edit waiting for it", () => {
  const { root, view, sent } = openSettings();
  const dir = control(root, "settings-logdir");
  dir.value = "D:\\SC\\LIVE";
  dir.oninput();
  settingsButton(root, "Save and rebuild").onclick();
  const request = sent.at(-1).request;

  // An earlier save's error, still in effect, arrives with another update before this save starts.
  view.receive(settingsMessage({ logsNote: { text: "Nothing was saved.", error: true }, savedRequest: request - 1, refreshing: true }));
  assert.equal(control(root, "settings-logdir").value, "D:\\SC\\LIVE");

  view.receive(settingsMessage({ logDir: "D:\\SC\\LIVE", logsNote: { text: "Saved.", error: false }, savedRequest: request }));
  assert.equal(settingsButton(root, "Save and rebuild").disabled, true);
  view.receive(settingsMessage({ logDir: "F:\\Other" }));
  assert.equal(control(root, "settings-logdir").value, "F:\\Other");
});

test("a field left alone keeps following the plugin while the other is edited", () => {
  const { root, view } = openSettings();
  const dir = control(root, "settings-logdir");
  dir.value = "D:\\SC\\LIVE";
  dir.oninput();

  // A character reset moved the date forward meanwhile.
  view.receive(settingsMessage({ inceptionDate: "2026-12-05" }));

  assert.equal(control(root, "settings-date").value, "2026-12-05");
  assert.equal(control(root, "settings-logdir").value, "D:\\SC\\LIVE");
});

test("a log pass does not redraw the Settings tab under an open picker", () => {
  const { root, view } = openSettings();
  const before = control(root, "settings-date");

  view.receive(data);

  assert.equal(control(root, "settings-date"), before);
});

test("a second click on Save and rebuild before the plugin answers sends nothing more", () => {
  const { root, view, sent } = openSettings();
  const date = control(root, "settings-date");
  date.value = "2026-11-20";
  date.onchange();

  settingsButton(root, "Save and rebuild").onclick();
  assert.equal(settingsButton(root, "Save and rebuild").disabled, true, "grey at once, not when the rebuild starts");
  settingsButton(root, "Save and rebuild").onclick();
  assert.equal(sent.filter((m) => m.command === "saveLogSource").length, 1);

  view.receive(settingsMessage({ inceptionDate: "2026-11-20", logsNote: { text: "Saved.", error: false }, savedRequest: sent.at(-1).request }));
  assert.ok(!pageText(root).includes("Not saved yet."), "the answer lets go of the draft");

  control(root, "settings-date").value = "2026-11-21";
  control(root, "settings-date").onchange();
  settingsButton(root, "Save and rebuild").onclick();
  assert.equal(sent.filter((m) => m.command === "saveLogSource").length, 2, "the next edit can be saved");
});

test("a save that gets no answer is let go after a while, unless its rebuild is running", (t) => {
  t.mock.timers.enable({ apis: ["setTimeout"] });
  const { root, view, sent } = openSettings();
  const date = control(root, "settings-date");
  date.value = "2026-11-20";
  date.onchange();

  settingsButton(root, "Save and rebuild").onclick();
  view.receive(settingsMessage({ rebuilding: true }));
  t.mock.timers.tick(10_000);
  assert.equal(settingsButton(root, "Save and rebuild").disabled, true, "a running rebuild will answer");

  view.receive(settingsMessage({ rebuilding: false }));
  t.mock.timers.tick(10_000);
  assert.equal(settingsButton(root, "Save and rebuild").disabled, false, "no answer: the save is let go");
  assert.ok(pageText(root).includes("Not saved yet."), "the draft stays as typed");
  settingsButton(root, "Save and rebuild").onclick();
  assert.equal(sent.filter((m) => m.command === "saveLogSource").length, 2, "and can be saved again");
});

test("editing the log source keeps its fields in place, so a date typed digit by digit is not cut short", () => {
  const { root } = openSettings();
  const date = control(root, "settings-date");
  const dir = control(root, "settings-logdir");

  date.value = "2026-11-20";
  date.onchange();
  dir.value = "D:\\SC\\LIVE";
  dir.oninput();
  date.value = "2026-11-21";
  date.onchange();

  assert.equal(control(root, "settings-date"), date);
  assert.equal(control(root, "settings-logdir"), dir);
  assert.equal(settingsButton(root, "Save and rebuild").disabled, false);
  assert.ok(pageText(root).includes("Not saved yet."));

  settingsButton(root, "Clear").onclick();
  assert.equal(control(root, "settings-date"), date);
  assert.equal(date.value, "");
  assert.equal(settingsButton(root, "Clear").disabled, true);
});

// main.js's own start-up, as OCRX runs it: ocrx-page.js has defined window.ocrx before the module loads,
// and the page talks to the plugin through it and nothing else.
test("in OCRX the page talks to the plugin only through the bridge", async () => {
  const posted = [];
  let deliver = null;
  const app = new FakeNode("div");
  globalThis.window = { ocrx: { post: (message) => posted.push(message), onMessage: (fn) => { deliver = fn; } } };
  globalThis.document = { createElement: fakeDoc.createElement, get activeElement() { return fakeDoc.activeElement; }, getElementById: () => app };
  try {
    await import("../../src/ItemTrackerPlugin/view/main.js?hosted");
  } finally {
    delete globalThis.window;
    delete globalThis.document;
  }

  assert.ok(pageText(app).includes("Settings"), "drawn before anything arrives");
  assert.equal(typeof deliver, "function");
  deliver(data);
  deliver({ type: "ocrx:view-memory", data: { place: "141810852", resetSeen: null } });
  assert.equal(chosen(app, "Place"), "Levski (1)");

  choose(app, "Place", "Keeger");
  assert.deepEqual(posted.at(-1), { type: "ocrx:command", command: "remember", place: "3058615591", resetSeen: null });

  deliver(settingsMessage());
  click(app, "Settings");
  settingsButton(app, "Rescan logs now").onclick();
  assert.deepEqual(posted.at(-1), { type: "ocrx:command", command: "rescanLogs" });
});
