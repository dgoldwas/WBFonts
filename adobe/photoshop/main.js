// WBFonts for Photoshop: activates the fonts a document's text layers use, from your WBFonts libraries.
//
// On open (and from the panel or Plugins menu) it lists the fonts the text layers use, compares them with the fonts
// Photoshop has, asks WBFonts to activate the missing ones, waits until Photoshop sees them, then updates the text
// layers (Type > Update All Text Layers).
const { app, action, core } = require("photoshop");
const { Bridge, uniqueFonts, delay, errorText } = require("./bridge.js");
const panel = require("./panel.js");

const bridge = new Bridge("photoshop");
const quiet = { dialogOptions: "dontDisplay" };

function textLayerIds(layers, ids = []) {
  for (const layer of layers || []) {
    if (layer.kind === "text" || String(layer.kind).toLowerCase() === "text") ids.push(layer.id);
    if (layer.layers && layer.layers.length) textLayerIds(layer.layers, ids);
  }
  return ids;
}

/** The fonts the document's text layers use: [{ ps, family, style }]. */
async function documentFonts(doc) {
  const ids = textLayerIds(doc.layers);
  if (!ids.length) return [];
  const replies = await action.batchPlay(ids.map(id => ({
    _obj: "get",
    _target: [{ _property: "textKey" }, { _ref: "layer", _id: id }, { _ref: "document", _id: doc.id }],
    _options: quiet,
  })), {});
  const fonts = [];
  for (const reply of replies) {
    const text = reply && reply.textKey;
    if (!text) continue;
    for (const range of text.textStyleRange || []) {
      const style = range.textStyle || {};
      if (style.fontPostScriptName || style.fontName)
        fonts.push({ ps: style.fontPostScriptName || undefined, family: style.fontName || undefined, style: style.fontStyleName || undefined });
    }
  }
  // Photoshop's placeholder for an empty selection is never a real font.
  return uniqueFonts(fonts).filter(f => f.ps !== "AdobeInvisFont");
}

/** The PostScript names of every font Photoshop can use now. */
async function installedFonts() {
  try {
    const [reply] = await action.batchPlay([{
      _obj: "get",
      _target: [{ _property: "fontList" }, { _ref: "application", _enum: "ordinal", _value: "targetEnum" }],
      _options: quiet,
    }], {});
    const names = reply && reply.fontList && reply.fontList.fontPostScriptName;
    if (Array.isArray(names) && names.length) return new Set(names);
  } catch (_) { /* fall back to the DOM */ }
  return new Set(Array.from(app.fonts, f => f.postScriptName));
}

const label = f => f.ps || [f.family, f.style].filter(Boolean).join(" ");

async function check() {
  const doc = app.activeDocument;
  if (!doc) return { text: "Open a document to check its fonts.", kind: "idle", fonts: [] };
  const name = doc.title || doc.name;
  const used = await documentFonts(doc);
  if (!used.length) return { document: name, text: "This document has no text layers.", kind: "ok", fonts: [] };

  const installed = await installedFonts();
  // Every font goes to WBFonts, not only the ones Photoshop lacks: Photoshop keeps listing a font that was turned off
  // while it ran, then fails to draw it ("Selected font failed…"). WBFonts knows whether the font is really active.
  let reply;
  try { reply = await bridge.activate(name, used); }
  catch (error) {
    const missing = used.filter(f => !f.ps || !installed.has(f.ps));
    return {
      document: name,
      text: errorText(error) + (missing.length ? ` Photoshop is missing ${missing.length} of this document's ${used.length} font(s).` : ""),
      kind: missing.length ? "error" : "idle",
      fonts: used.map(f => ({ label: label(f), status: f.ps && installed.has(f.ps) ? "inApp" : "missing" })),
    };
  }
  const results = reply.results || [];
  // A font WBFonts doesn't have may still come with Photoshop or another Adobe app; then nothing is wrong.
  const status = r => (r.status === "notFound" && r.ps && installed.has(r.ps)) ? "inApp" : r.status;
  const fonts = results.map(r => ({ label: label(r), status: status(r) }));
  const activated = results.filter(r => r.status === "activated" && r.ps).map(r => r.ps);

  if (activated.length) {
    // Photoshop picks up new fonts a moment after Windows announces them; one it listed already (stale) needs the
    // same moment to load its file again.
    let seen = installed;
    for (let i = 0; i < 40 && activated.some(ps => !seen.has(ps)); i++) {
      await delay(500);
      seen = await installedFonts();
    }
    await delay(500);
    if (app.activeDocument && app.activeDocument.id === doc.id) {
      try {
        await core.executeAsModal(() => action.batchPlay([{ _obj: "updateLayouts", _options: quiet }], {}),
          { commandName: "Update text layers for activated fonts" });
      } catch (_) { /* another modal operation is running; the layers update when they are next edited */ }
    }
  }
  const problems = fonts.filter(f => f.status !== "activated" && f.status !== "available" && f.status !== "inApp").length;
  const text = activated.length
    ? `Activated ${activated.length} font(s)` + (problems ? `; ${problems} can't be found.` : ".")
    : problems ? `${problems} of ${fonts.length} font(s) can't be found in WBFonts or Photoshop.` : `All ${fonts.length} font(s) are available.`;
  return { document: name, text, kind: problems ? "warn" : "ok", fonts };
}

function setup(onOpened) {
  // Each document is checked once, the first time it is the active one. The open event is quickest, but opens made by
  // scripts and some other paths don't send it, so the active document is also looked at every 1.5 seconds.
  const seen = new Set();
  let timer = null;
  const look = () => {
    let doc;
    try { doc = app.activeDocument; } catch (_) { return; }
    if (!doc || seen.has(doc.id)) return;
    seen.add(doc.id);
    clearTimeout(timer);
    timer = setTimeout(onOpened, 400);
  };
  try { action.addNotificationListener(["open"], () => setTimeout(look, 0)); } catch (_) { /* the timer still works */ }
  setInterval(look, 1500);
}

panel.start({ client: "photoshop", setup, check });
