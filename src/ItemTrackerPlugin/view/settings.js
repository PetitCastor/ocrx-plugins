// The Settings tab: the tracker's settings and the actions the engine's Settings panel has no control
// for. It changes settings, never the ledger: what the tracker knows still comes only from the logs and
// the screen. Every change goes to the plugin as a request (see Window/ViewCommand.cs), and what is shown
// is what the plugin says is in effect, except the log folder and inception date being edited, which
// wait for "Save and rebuild" because saving them wipes the ledger and reads the logs again.

import { el } from "./dom.js";
import { formatTime } from "./model.js";

export const COMMAND_MESSAGE = "ocrx:command";

/**
 * @param {Document} doc
 * @param {object|null} settings what the plugin says is in effect, or null before it has said
 * @param {{logDir: string, inceptionDate: string, dirty: boolean, saving: boolean}} draft the log source being
 *   edited, and whether a save of it is waiting for the plugin's answer
 * @param {object} on the tab's handlers, from main.js
 */
export function renderSettings(doc, settings, draft, on) {
  const pane = el(doc, "main", "settings");
  if (!settings) {
    pane.append(el(doc, "p", "empty", "Waiting for the tracker to start."));
    return pane;
  }

  pane.append(logsPanel(doc, settings, draft, on), namesPanel(doc, settings, on), windowPanel(doc, settings, on));
  return pane;
}

// The log source's controls whose state follows the draft. An edit updates them in place instead of
// redrawing the tab, which would replace the date field under someone typing a year into it and send
// the caret back to its first segment.
const busyWith = (settings, draft) => settings.rebuilding || settings.rescanning || draft.saving;
const saveState = (settings, draft) =>
  settings.rebuilding || draft.saving ? "Rebuilding the ledger from the logs…" : draft.dirty ? "Not saved yet." : "";
// The newest patch reset in the logs, as the date field takes it, or null. A search for it runs when the
// window opens and again after a save, a rescan or a panel edit; the date already known for the same folder
// stays on the button meanwhile.
const lastResetLabel = (settings) =>
  settings.lastReset ? `Set to last patch reset (${settings.lastReset})`
    : settings.findingReset ? "Looking for the last patch reset…"
      : settings.resetSearchFailed ? "Could not read the logs for a patch reset" : "No patch reset in the logs";
const lastResetUnusable = (settings, draft) => !settings.lastReset || draft.inceptionDate === settings.lastReset;

/**
 * Brings the log source's controls in line with `draft` without rebuilding them.
 * @param {Element} root the view, Settings tab drawn or not
 * @param {object|null} settings
 * @param {{logDir: string, inceptionDate: string, dirty: boolean, saving: boolean}} draft
 */
export function refreshLogSource(root, settings, draft) {
  if (!settings) return;
  const find = (className) => root.querySelector?.(`.${className}`) ?? null;
  const dir = find("settings-logdir");
  if (dir && dir.value !== draft.logDir) dir.value = draft.logDir;
  const date = find("settings-date");
  if (date && date.value !== draft.inceptionDate) date.value = draft.inceptionDate;
  const clear = find("settings-clear");
  if (clear) clear.disabled = draft.inceptionDate === "";
  const lastReset = find("settings-last-reset");
  if (lastReset) lastReset.disabled = lastResetUnusable(settings, draft);
  const save = find("settings-save");
  if (save) save.disabled = !draft.dirty || busyWith(settings, draft);
  const state = find("settings-state");
  if (state) state.textContent = saveState(settings, draft);
}

function panel(doc, title, lead) {
  const box = el(doc, "section", "panel");
  box.append(el(doc, "h2", "panel-title", title));
  if (lead) box.append(el(doc, "p", "note", lead));
  return box;
}

function button(doc, className, label, onclick, disabled = false) {
  const node = el(doc, "button", className, label);
  node.setAttribute("type", "button");
  node.disabled = disabled;
  node.onclick = onclick;
  return node;
}

function field(doc, id, label) {
  const node = el(doc, "label", "field-label", label);
  node.setAttribute("for", id);
  return node;
}

function note(doc, said) {
  if (!said) return null;
  const node = el(doc, "p", said.error ? "result result-error" : "result", said.text);
  node.setAttribute("role", said.error ? "alert" : "status");
  return node;
}

function logsPanel(doc, settings, draft, on) {
  const box = panel(doc, "Logs",
    "What the tracker reads. Saving a change here wipes the ledger and reads the logs again from the inception date.");

  const dir = el(doc, "input", "field-input settings-logdir");
  dir.setAttribute("id", "settings-logdir");
  dir.setAttribute("type", "text");
  dir.setAttribute("spellcheck", "false");
  dir.setAttribute("placeholder", settings.defaultLogDir ?? "");
  dir.value = draft.logDir;
  dir.oninput = () => on.logDir(dir.value);
  const dirRow = el(doc, "div", "field-row");
  dirRow.append(dir, button(doc, "action settings-browse", "Browse…", () => on.browse()));
  box.append(
    field(doc, "settings-logdir", "Game log folder"),
    dirRow,
    el(doc, "p", "hint", `The Star Citizen folder that holds Game.log, such as LIVE. Blank finds it: ${settings.defaultLogDir}`),
  );

  const date = el(doc, "input", "field-input field-date settings-date");
  date.setAttribute("id", "settings-date");
  date.setAttribute("type", "date");
  date.value = draft.inceptionDate;
  date.onchange = () => on.inceptionDate(date.value);
  const dateRow = el(doc, "div", "field-row");
  dateRow.append(
    date,
    button(doc, "action settings-clear", "Clear", () => on.inceptionDate(""), draft.inceptionDate === ""),
    button(doc, "action settings-last-reset", lastResetLabel(settings), () => on.inceptionDate(settings.lastReset),
      lastResetUnusable(settings, draft)),
  );
  box.append(
    field(doc, "settings-date", "Inception date"),
    dateRow,
    el(doc, "p", "hint",
      "Everything logged before this day is ignored, such as what came before the last wipe. Blank reads the whole history. A character reset moves it to the day of the reset, but only forward: a day set past the reset hides it, and \"Set to last patch reset\" brings the date back to it."),
  );

  const busy = settings.rebuilding || settings.rescanning;
  const saveRow = el(doc, "div", "field-row");
  saveRow.append(
    button(doc, "action action-primary settings-save", "Save and rebuild", () => on.save(), !draft.dirty || busyWith(settings, draft)),
    el(doc, "span", "hint settings-state", saveState(settings, draft)),
  );
  box.append(saveRow);

  const rescanRow = el(doc, "div", "field-row");
  rescanRow.append(
    button(doc, "action settings-rescan", settings.rescanning ? "Reading the logs…" : "Rescan logs now", () => on.rescan(), busy),
    el(doc, "span", "hint", "Reads what the game logged since the last read, without wiping anything."),
  );
  box.append(rescanRow);

  const said = note(doc, settings.logsNote);
  if (said) box.append(said);
  return box;
}

function namesPanel(doc, settings, on) {
  const box = panel(doc, "Names",
    "Item and station names come from the Star Citizen wiki. They download by themselves when missing; refresh after a patch adds items or places.");

  const when = (at) => (at ? formatTime(at) : "never downloaded");
  const facts = el(doc, "dl", "facts");
  facts.append(
    el(doc, "dt", "", "Item names"), el(doc, "dd", "", when(settings.wiki?.items)),
    el(doc, "dt", "", "Place list"), el(doc, "dd", "", when(settings.wiki?.places)),
  );
  box.append(facts);

  const row = el(doc, "div", "field-row");
  row.append(button(doc, "action settings-refresh", settings.refreshing ? "Downloading from the wiki…" : "Refresh from wiki",
    () => on.refreshWiki(), settings.refreshing));
  box.append(row);

  const said = note(doc, settings.namesNote);
  if (said) box.append(said);
  return box;
}

function windowPanel(doc, settings, on) {
  const box = panel(doc, "Window", null);

  const open = el(doc, "input", "settings-open");
  open.setAttribute("id", "settings-open");
  open.setAttribute("type", "checkbox");
  open.checked = settings.openAtStartup === true;
  open.onchange = () => on.openAtStartup(open.checked);
  const openRow = el(doc, "div", "field-row");
  openRow.append(open, field(doc, "settings-open", "Open this window when OCRX starts the plugin"));
  box.append(openRow, el(doc, "p", "hint", "Its icon in the notification area opens it at any time. Takes effect at the next start."));

  const theme = el(doc, "select", "picker settings-theme");
  theme.setAttribute("id", "settings-theme");
  for (const t of settings.themes ?? []) {
    const option = el(doc, "option", "", t.label);
    option.value = t.value;
    theme.append(option);
  }
  theme.value = settings.theme;
  theme.onchange = () => on.theme(theme.value);
  box.append(field(doc, "settings-theme", "Theme"), theme);
  return box;
}
