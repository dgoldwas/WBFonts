// WBFonts for Photoshop: activates the fonts a document's text layers use, from your WBFonts libraries.
//
// On open (and from the panel or Plugins menu) it lists the fonts the text layers use, compares them with the fonts
// Photoshop has, asks WBFonts to activate the missing ones, waits until Photoshop sees them, then updates the text
// layers (Type > Update All Text Layers).
const { app, action, core } = require("photoshop");
const { Bridge, uniqueFonts, summary, delay } = require("./bridge.js");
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
  // A font Photoshop lacks may still be named by family only; those are always asked about.
  const missing = used.filter(f => !f.ps || !installed.has(f.ps));
  if (!missing.length) return { document: name, text: `All ${used.length} font(s) are available.`, kind: "ok", fonts: [] };

  const reply = await bridge.activate(name, missing);
  const results = reply.results || [];
  const fonts = results.map(r => ({ label: label(r), status: r.status }));
  const wanted = results.filter(r => (r.status === "activated" || r.status === "available") && r.ps).map(r => r.ps);

  // Photoshop picks up new fonts a moment after Windows announces them.
  let seen = installed;
  for (let i = 0; i < 40 && wanted.some(ps => !seen.has(ps)); i++) {
    await delay(500);
    seen = await installedFonts();
  }
  const ready = wanted.filter(ps => seen.has(ps));

  if (ready.length && app.activeDocument && app.activeDocument.id === doc.id) {
    try {
      await core.executeAsModal(() => action.batchPlay([{ _obj: "updateLayouts", _options: quiet }], {}),
        { commandName: "Update text layers for activated fonts" });
    } catch (_) { /* another modal operation is running; the layers update when they are next edited */ }
  }
  const stillMissing = wanted.length - ready.length;
  const notFound = results.filter(r => r.status !== "activated" && r.status !== "available").length;
  let text = summary(reply) + ".";
  if (stillMissing) text += ` Photoshop doesn't list ${stillMissing} of them yet; try again in a moment.`;
  return { document: name, text, kind: notFound || stillMissing ? "warn" : "ok", fonts };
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
