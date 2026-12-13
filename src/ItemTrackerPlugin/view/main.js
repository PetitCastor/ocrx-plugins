// Entry of the Item Tracker view. OCRX shows this page inside its window (or a pop-out) and relays
// messages between it and the plugin through the SDK's bridge, ocrx-page.js, loaded first by index.html.
// The plugin posts its data document, once the page has opened and again on every change, the settings
// in effect, and what the page asked it to remember. The page sends back requests from its Settings tab
// (settings.js) and the place and dismissed reset notice it wants remembered: the page runs in a
// sandboxed frame where browser storage throws, so the plugin keeps them.

import { SETTINGS_TAB, renderView } from "./render.js";
import { COMMAND_MESSAGE, refreshLogSource } from "./settings.js";

// The plugin wraps the document as { type: "ocrx:view-data", data }. A bare document is taken as it
// comes, which is what a plain test harness posts.
const VIEW_DATA_MESSAGE = "ocrx:view-data";
// The settings in effect, and the answer to the folder picker (Page/SettingsMessage.cs).
const SETTINGS_MESSAGE = "ocrx:view-settings";
const FOLDER_PICKED_MESSAGE = "ocrx:folder-picked";
// What the page asked the plugin to remember, sent back on every opening (Page/PageMemory.cs).
const MEMORY_MESSAGE = "ocrx:view-memory";

// The classes of the controls that get the focus back after a redraw; the first two keep their caret.
const KEEP_FOCUS = [
  "search", "settings-logdir", "picker-system", "picker-place", "settings-date",
  "settings-browse", "settings-clear", "settings-last-reset", "settings-save", "settings-rescan", "settings-refresh",
];
const KEEP_CARET = ["search", "settings-logdir"];
// What "Save and rebuild" sends, each edited and followed on its own.
const SOURCE_FIELDS = ["logDir", "inceptionDate"];
// How long a save waits for the plugin's answer, or for its rebuild to start, before the page lets it go.
const SAVE_ANSWER_WAIT = 10_000;

/**
 * @param {Element} root where the view is built
 * @param {Document} doc the document to create nodes with
 * @param {{load: () => object|null, save: (kept: object) => void}} [memory] keeps the picked place and the
 *   dismissed reset notice between openings of the page; the view works the same without it. What it
 *   loads at once is used at once; the plugin's copy arrives later as an "ocrx:view-memory" message
 * @param {(message: object) => void} [send] takes the Settings tab's requests to the plugin; without it
 *   the tab shows but asks for nothing
 */
export function createView(root, doc, memory, send) {
  const kept = memory?.load() ?? {};
  const ui = {
    tab: "locations",
    query: "",
    selected: null,
    place: typeof kept.place === "string" ? kept.place : null,
    // The quick filters hold across tabs and places, but not between openings of the page.
    category: null,
    bought: false,
    // The character reset whose notice the player closed, by when it happened.
    resetSeen: typeof kept.resetSeen === "string" ? kept.resetSeen : null,
  };
  let data = null;
  let settings = null;
  // The log folder and inception date as typed. Each follows the plugin's value until it is edited, then
  // waits for "Save and rebuild", so a date a character reset moved still shows while only the folder is
  // being changed. `saving` is what the last save sent, under a number the plugin hands back when it ends.
  const draft = { logDir: "", inceptionDate: "", edited: { logDir: false, inceptionDate: false } };
  const isDirty = () => draft.edited.logDir || draft.edited.inceptionDate;
  let saving = null;
  // Numbered from a random start: the plugin keeps the number of the last save it ended, and one from an
  // earlier opening of the page must not be taken for the end of a save this page just sent.
  let lastRequest = Math.floor(Math.random() * 1_000_000_000);

  const ask = (command, fields = {}) => send?.({ type: COMMAND_MESSAGE, command, ...fields });
  // The plugin answers every save it receives, but a save can be lost on its way (the relay drops a
  // request sent while the plugin reconnects, or when its queue is full). With no answer and no rebuild
  // running after SAVE_ANSWER_WAIT, the page lets the save go, so the button does not stay grey for good;
  // the draft stays as typed, to save again.
  const watchSave = (request) => {
    const timer = setTimeout(() => {
      if (saving?.request !== request) return;
      if (settings?.rebuilding) return watchSave(request);
      saving = null;
      refreshLogSource(root, settings, shownDraft());
    }, SAVE_ANSWER_WAIT);
    timer?.unref?.();
  };
  const shownDraft = () => ({ logDir: draft.logDir, inceptionDate: draft.inceptionDate, dirty: isDirty(), saving: saving !== null });
  // An edit changes the draft and the controls that follow it, in place: see refreshLogSource.
  const edit = (field, value) => {
    draft[field] = value;
    draft.edited[field] = true;
    refreshLogSource(root, settings, shownDraft());
  };

  const remember = () => memory?.save({ place: ui.place, ...(ui.resetSeen ? { resetSeen: ui.resetSeen } : {}) });
  const draw = () => renderView(root, { doc, data, settings, draft: shownDraft(), ui, on });
  const on = {
    tab: (tab) => { ui.tab = tab; ui.selected = null; draw(); },
    // Typing rebuilds the list but not the search box, or the caret would jump out from under the user.
    query: (query) => { ui.query = query; drawKeepingFocus(); },
    select: (id) => { ui.selected = id; draw(); },
    place: (id) => { ui.place = id; ui.selected = null; remember(); drawKeepingFocus(); },
    category: (id) => { ui.category = id; drawKeepingFocus(); },
    bought: (only) => { ui.bought = only; drawKeepingFocus(); },
    dismissReset: (at) => { ui.resetSeen = at; remember(); draw(); },
    settings: {
      logDir: (value) => edit("logDir", value),
      inceptionDate: (value) => edit("inceptionDate", value),
      browse: () => ask("browseLogDir", { logDir: draft.logDir }),
      // One save at a time: a second click before the plugin answers the first would be refused as a
      // rebuild already running, and its answer would take the place of the first one's, so the draft
      // would never be let go. The button goes grey at once rather than when "Rebuilding" arrives.
      save: () => {
        if (saving) return;
        saving = { request: ++lastRequest, logDir: draft.logDir, inceptionDate: draft.inceptionDate };
        ask("saveLogSource", saving);
        watchSave(saving.request);
        refreshLogSource(root, settings, shownDraft());
      },
      rescan: () => ask("rescanLogs"),
      refreshWiki: () => ask("refreshWiki"),
    },
  };

  /**
   * The plugin's settings arrived. An edit stays as typed until the save that sent it ends without an
   * error: a folder that does not exist is still there to correct, and anything typed while the rebuild
   * ran is newer than what was saved, so it stays too.
   */
  function takeSettings(next) {
    settings = next;
    if (saving && next.savedRequest === saving.request) {
      if (!next.logsNote?.error) {
        for (const field of SOURCE_FIELDS) if (draft[field] === saving[field]) draft.edited[field] = false;
      }
      saving = null;
    }
    for (const field of SOURCE_FIELDS) if (!draft.edited[field]) draft[field] = next[field] ?? "";
  }

  // A redraw replaces the search box, the dropdowns and the quick filters. The one in use gets the focus
  // back: the caret must not jump out from under someone typing, arrowing through a closed dropdown must
  // not stop after its first step, and a filter pressed from the keyboard must not send the focus away.
  function drawKeepingFocus() {
    const focused = doc.activeElement;
    const chip = String(focused?.className ?? "").split(" ").find((c) => c.startsWith("chip-") && c !== "chip-on" && c !== "chip-count");
    const which = KEEP_FOCUS.find((c) => focused?.classList?.contains(c)) ?? chip;
    const position = KEEP_CARET.includes(which) ? focused.selectionStart : null;
    draw();
    const again = which ? root.querySelector?.(`.${which}`) : null;
    if (!again) return;
    again.focus();
    if (position != null) again.setSelectionRange(position, position);
  }

  // The plugin's copy of what was remembered. It arrives after the page has drawn, so it fills only what
  // this opening has not chosen yet: a place picked in the meantime is newer.
  function takeMemory(kept) {
    if (kept === null || typeof kept !== "object") return;
    let changed = false;
    if (ui.place === null && typeof kept.place === "string") { ui.place = kept.place; changed = true; }
    if (ui.resetSeen === null && typeof kept.resetSeen === "string") { ui.resetSeen = kept.resetSeen; changed = true; }
    if (changed && ui.tab !== SETTINGS_TAB) drawKeepingFocus();
  }

  return {
    ui,
    receive(message) {
      if (message?.type === MEMORY_MESSAGE) {
        takeMemory(message.data);
        return;
      }
      if (message?.type === SETTINGS_MESSAGE) {
        if (message.data === null || typeof message.data !== "object") return;
        takeSettings(message.data);
        if (ui.tab === SETTINGS_TAB) drawKeepingFocus();
        return;
      }
      if (message?.type === FOLDER_PICKED_MESSAGE) {
        if (typeof message.path === "string" && message.path !== "") edit("logDir", message.path);
        return;
      }
      const next = message?.type === VIEW_DATA_MESSAGE ? message.data : message;
      // Only the plugin's document, or its absence, replaces what is shown: a stray message must not blank the page.
      if (next !== null && (typeof next !== "object" || next.schema === undefined)) return;
      data = next;
      // The Settings tab shows nothing of the document but its foot; redrawing it on every log pass would
      // close a date picker or a dropdown open in it.
      if (ui.tab !== SETTINGS_TAB) drawKeepingFocus();
    },
    draw,
  };
}

// The bridge (ocrx-page.js) is the only way in or out. Opened outside OCRX, as in a browser while
// developing it, the bridge posts nothing and no message arrives, so the page waits for the tracker.
if (typeof window !== "undefined" && typeof document !== "undefined" && window.ocrx) {
  const bridge = window.ocrx;
  const send = (message) => {
    try {
      bridge.post(message);
    } catch (error) {
      // Over the relay's size limit, which no request of this page comes near: drop it, keep the page.
      console.error(error);
    }
  };
  const pluginMemory = {
    load: () => null,
    save: (kept) => send({ type: COMMAND_MESSAGE, command: "remember", place: kept.place ?? null, resetSeen: kept.resetSeen ?? null }),
  };
  const view = createView(document.getElementById("app"), document, pluginMemory, send);
  view.draw();
  bridge.onMessage((message) => view.receive(message));
}
