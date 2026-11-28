// The WBFonts panel and the "check as documents open" switch, shared by the Photoshop and InDesign plug-ins.
//
// A host module gives:
//   client             "photoshop" or "indesign"
//   setup(onOpened)    calls onOpened() after a document opens
//   check()            activates what WBFonts has of the active document's fonts; returns a view (below)
//   peek(fresh)        the active document's fonts now, changing nothing; fresh = read the document again
//   docKey()           something that changes when the active document does (null when none is open)
// A view is { document, text, kind, fonts: [{ label, status, note? }], action?: { label, run() } }.
//
// The panel shows two things: a message about what it just did ("Activated 2 font(s).", closable, gone after a while),
// and the active document's fonts as they are now, checked again every few seconds while the panel is visible.
const { entrypoints } = require("uxp");
const { log, errorText, statusLabels } = require("./bridge.js");

const AUTO_KEY = "wbfonts.autoActivate";
const NOTICE_MS = 15000;
const POLL_MS = 3000;

function readAuto() {
  try { return localStorage.getItem(AUTO_KEY) !== "off"; } catch (_) { return true; }
}

function start(host) {
  let current = null;  // the active document's fonts as last checked
  let notice = null;   // { text, kind, until }: what the panel just did
  let busy = false;    // a check or a switch is running
  let peeking = false;
  let visible = false;
  let lastKey;
  let wired = false;

  const element = id => document.getElementById(id);

  function render() {
    const box = element("statusBox");
    if (!box) return;
    const showNotice = !busy && notice && Date.now() < notice.until;
    const state = busy ? { text: "Checking fonts…", kind: "busy" }
      : showNotice ? notice
      : current || { text: "Ready", kind: "idle" };
    element("status").textContent = state.text;
    box.setAttribute("data-kind", state.kind);
    element("dismiss").style.display = showNotice ? "block" : "none";
    element("check").disabled = busy;
    const fix = element("fix");
    fix.style.display = current && current.action && !busy ? "block" : "none";
    if (current && current.action) fix.textContent = current.action.label;

    const list = element("list");
    list.innerHTML = "";
    if (!current || !current.document) return;
    const heading = document.createElement("div");
    heading.className = "document";
    heading.textContent = current.document;
    list.appendChild(heading);
    // Fonts that need attention first, then what was activated, then the rest; each group by name.
    const ranks = { conflict: 0, notFound: 0, missing: 0, fileMissing: 0, turnedOffInWindows: 0, type1: 0, otherName: 0, notListed: 0,
      restart: 0, inactive: 0, activated: 1 };
    const rank = status => (status in ranks ? ranks[status] : 2);
    const sorted = (current.fonts || []).slice().sort((a, b) => rank(a.status) - rank(b.status) || a.label.localeCompare(b.label));
    for (const font of sorted) {
      const row = document.createElement("div");
      row.className = "font";
      const name = document.createElement("span");
      name.className = "name";
      name.textContent = font.label;
      const state = document.createElement("span");
      state.className = "state";
      state.setAttribute("data-status", font.status);
      state.textContent = font.note || statusLabels[font.status] || font.status;
      if (font.detail) row.title = font.detail;
      row.appendChild(name);
      row.appendChild(state);
      list.appendChild(row);
    }
  }

  function say(text, kind) {
    notice = { text, kind, until: Date.now() + NOTICE_MS };
    setTimeout(render, NOTICE_MS + 50);
  }

  /** Checks the active document again without changing anything; quiet about errors (the last view stays). */
  async function refresh(fresh) {
    if (busy || peeking) return;
    peeking = true;
    // A message about what the panel did goes as soon as the fonts' state moves on from it (another document, fonts
    // turned off in WBFonts), so it never contradicts the list.
    const signature = view => view ? (view.document || "") + "|" + (view.fonts || [])
      .map(f => f.label + ":" + (f.status === "activated" ? "available" : f.status)).sort().join(",") : "";
    try {
      const before = signature(current);
      current = await host.peek(fresh);
      if (notice && signature(current) !== before) notice = null;
    }
    catch (_) { /* Photoshop or InDesign was busy (a dialog, typing); try again next time */ }
    finally { peeking = false; render(); }
  }

  async function run(reason) {
    if (busy) return;
    busy = true;
    render();
    try {
      const result = await host.check();
      current = result;
      say(result.text, result.kind);
      await log(host.client, `${reason}: ${result.document || "(no document)"}: ${result.text}`);
    } catch (error) {
      say(errorText(error), "error");
      // WBFonts not running is normal; it is shown in the panel but not written to the log for every document.
      if (!/isn't running/.test(errorText(error))) await log(host.client, `${reason}: error: ${errorText(error)}`);
    } finally {
      busy = false;
      lastKey = host.docKey();
      render();
    }
  }

  // Runs the switch the last check offered (to fonts WBFonts has under another name), then checks again.
  async function fix() {
    if (busy || !current || !current.action) return;
    const action = current.action;
    busy = true;
    render();
    let text, kind = "ok";
    try { text = await action.run(); }
    catch (error) { text = errorText(error); kind = "error"; }
    await log(host.client, `fix: ${text}`);
    busy = false;
    say(text, kind);
    await refresh(true);
  }

  host.setup(() => { if (readAuto()) run("opened"); });

  // While the panel is visible: follow the active document (read again when it changes or closes) and what WBFonts has
  // active (fonts turned on or off there show here within a few seconds).
  setInterval(() => {
    if (!visible || busy) return;
    const key = host.docKey();
    const changed = key !== lastKey;
    lastKey = key;
    refresh(changed);
  }, POLL_MS);

  entrypoints.setup({
    panels: {
      wbfonts: {
        show() {
          visible = true;
          if (!wired) {
            wired = true;
            const auto = element("auto");
            auto.checked = readAuto();
            auto.addEventListener("change", () => {
              try { localStorage.setItem(AUTO_KEY, auto.checked ? "on" : "off"); } catch (_) { }
            });
            element("check").addEventListener("click", () => run("panel"));
            element("fix").addEventListener("click", () => fix());
            element("refresh").addEventListener("click", () => { notice = null; refresh(true); });
            element("dismiss").addEventListener("click", () => { notice = null; render(); });
          }
          render();
          refresh(true);
        },
        hide() { visible = false; },
      },
    },
    commands: {
      check: () => run("menu"),
    },
  });
  log(host.client, "loaded");
}

module.exports = { start };
