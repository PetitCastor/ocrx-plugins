// Entry of the Item Tracker view. The plugin's own window (a WebView2) posts its data document to this
// page, once it has loaded and again on every change, and the settings in effect beside it. The only
// thing the page sends back is a request from its Settings tab (settings.js).

import { SETTINGS_TAB, renderView } from "./render.js";
import { COMMAND_MESSAGE, refreshLogSource } from "./settings.js";

// The window wraps the document as { type: "ocrx:view-data", data }. A bare document is taken as it
// comes, which is what a plain test harness posts.
const VIEW_DATA_MESSAGE = "ocrx:view-data";
// The settings in effect, and the answer to the folder picker (Window/SettingsMessage.cs).
const SETTINGS_MESSAGE = "ocrx:view-settings";
const FOLDER_PICKED_MESSAGE = "ocrx:folder-picked";

// The classes of the controls that get the focus back after a redraw; the first two keep their caret.
const KEEP_FOCUS = [
  "search", "settings-logdir", "picker-system", "picker-place", "settings-date", "settings-theme", "settings-open",
  "settings-browse", "settings-clear", "settings-last-reset", "settings-save", "settings-rescan", "settings-refresh",
];
const KEEP_CARET = ["search", "settings-logdir"];
// What "Save and rebuild" sends, each edited and followed on its own.
const SOURCE_FIELDS = ["logDir", "inceptionDate"];

/**
 * @param {Element} root where the view is built
 * @param {Document} doc the document to create nodes with
 * @param {{load: () => object|null, save: (kept: object) => void}} [memory] keeps the picked place between
 *   openings of the window; the view works the same without it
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
    // The quick filters hold across tabs and places, but not between openings of the window.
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
        refreshLogSource(root, settings, shownDraft());
      },
      rescan: () => ask("rescanLogs"),
      refreshWiki: () => ask("refreshWiki"),
      openAtStartup: (open) => ask("setOpenAtStartup", { value: open }),
      theme: (value) => ask("setTheme", { value }),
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

  return {
    ui,
    receive(message) {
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

// Browser storage can be missing or refuse access (a cleared or locked profile): the view then just
// opens where the player is, as on a first run.
const MEMORY_KEY = "itemTracker.view";
const browserMemory = {
  load() {
    try {
      return JSON.parse(window.localStorage.getItem(MEMORY_KEY) ?? "null");
    } catch {
      return null;
    }
  },
  save(kept) {
    try {
      window.localStorage.setItem(MEMORY_KEY, JSON.stringify(kept));
    } catch {
      // Nothing to do: the choice lasts for this opening only.
    }
  },
};

if (typeof window !== "undefined" && typeof document !== "undefined") {
  const webview = window.chrome?.webview;
  const view = createView(document.getElementById("app"), document, browserMemory, (message) => webview?.postMessage(message));
  // Only the host can post here: chrome.webview carries the plugin's messages and nothing else.
  webview?.addEventListener("message", (event) => view.receive(event.data));
  view.draw();
}
