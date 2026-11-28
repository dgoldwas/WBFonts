// The WBFonts panel and the "check as documents open" switch, shared by the Photoshop and InDesign plug-ins.
//
// A host module gives: { client, setup(onOpened) — calls onOpened() after a document opens,
//                        check() — finds the active document's missing fonts, activates them and returns
//                                  { document, fonts: [{ label, status }], text, kind } }.
const { entrypoints } = require("uxp");
const { log, errorText, statusLabels } = require("./bridge.js");

const AUTO_KEY = "wbfonts.autoActivate";

function readAuto() {
  try { return localStorage.getItem(AUTO_KEY) !== "off"; } catch (_) { return true; }
}

function start(host) {
  let last = null; // the last result, shown when the panel opens
  let running = null;

  const element = id => document.getElementById(id);
  function render() {
    const box = element("statusBox");
    if (!box) return;
    const state = running ? { text: "Checking fonts…", kind: "busy" } : (last || { text: "Ready", kind: "idle" });
    element("status").textContent = state.text;
    box.setAttribute("data-kind", state.kind);
    element("check").disabled = !!running;
    const fix = element("fix");
    fix.style.display = last && last.action && !running ? "block" : "none";
    if (last && last.action) fix.textContent = last.action.label;
    const list = element("list");
    list.innerHTML = "";
    if (!last || !last.fonts || !last.fonts.length) return;
    const heading = document.createElement("div");
    heading.className = "document";
    heading.textContent = last.document;
    list.appendChild(heading);
    // Fonts that need attention first, then what was activated, then the rest; each group by name.
    const ranks = { notFound: 0, missing: 0, fileMissing: 0, turnedOffInWindows: 0, type1: 0, otherName: 0, notListed: 0, activated: 1 };
    const rank = status => (status in ranks ? ranks[status] : 2);
    const sorted = last.fonts.slice().sort((a, b) => rank(a.status) - rank(b.status) || a.label.localeCompare(b.label));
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
      row.appendChild(name);
      row.appendChild(state);
      list.appendChild(row);
    }
  }

  function run(reason) {
    if (running) return running;
    running = (async () => {
      render();
      try {
        last = await host.check();
        if (last && last.text) await log(host.client, `${reason}: ${last.document || "(no document)"}: ${last.text}`);
      } catch (error) {
        last = { text: errorText(error), kind: "error", fonts: [] };
        // WBFonts not running is normal; it is shown in the panel but not written to the log for every document.
        if (!/isn't running/.test(errorText(error))) await log(host.client, `${reason}: error: ${errorText(error)}`);
      } finally {
        running = null;
        render();
      }
      return last;
    })();
    return running;
  }

  // Runs the fix the last check offered (switching text to fonts WBFonts has under another name), then checks again.
  async function fix() {
    if (running || !last || !last.action) return;
    const action = last.action;
    running = (async () => {
      render();
      let note;
      try { note = await action.run(); await log(host.client, `fix: ${note}`); }
      catch (error) { note = errorText(error); await log(host.client, `fix: error: ${note}`); }
      running = null;
      await run("after fix");
      if (note && last) { last.text = note + (last.text ? " " + last.text : ""); render(); }
    })();
  }

  host.setup(() => { if (readAuto()) run("opened"); });

  entrypoints.setup({
    panels: {
      wbfonts: {
        show() {
          const auto = element("auto");
          auto.checked = readAuto();
          auto.addEventListener("change", () => {
            try { localStorage.setItem(AUTO_KEY, auto.checked ? "on" : "off"); } catch (_) { }
          });
          element("check").addEventListener("click", () => run("panel"));
          element("fix").addEventListener("click", () => fix());
          render();
        },
      },
    },
    commands: {
      check: () => run("menu"),
    },
  });
  log(host.client, "loaded");
}

module.exports = { start };
