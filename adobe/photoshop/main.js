// WBFonts for Photoshop: activates the fonts a document's text layers use, from your WBFonts libraries.
//
// On open (and from the panel or Plugins menu) it lists the fonts the text layers use, asks WBFonts to activate the
// ones in your libraries that aren't active, waits until Photoshop sees them, then updates the text layers
// (Type > Update All Text Layers). A font WBFonts has only under another PostScript name can be switched to, on request.
const { app, action, core } = require("photoshop");
const { Bridge, uniqueFonts, delay, errorText, summarize } = require("./bridge.js");
const panel = require("./panel.js");

const bridge = new Bridge("photoshop");
const quiet = { dialogOptions: "dontDisplay" };

function textLayers(layers, found = []) {
  for (const layer of layers || []) {
    if (layer.kind === "text" || String(layer.kind).toLowerCase() === "text") found.push(layer);
    if (layer.layers && layer.layers.length) textLayers(layer.layers, found);
  }
  return found;
}

/** Each text layer with the fonts its text uses: [{ layer, fonts: [{ ps, family, style }] }]. */
async function layerFonts(doc) {
  const layers = textLayers(doc.layers);
  if (!layers.length) return [];
  const replies = await action.batchPlay(layers.map(layer => ({
    _obj: "get",
    _target: [{ _property: "textKey" }, { _ref: "layer", _id: layer.id }, { _ref: "document", _id: doc.id }],
    _options: quiet,
  })), {});
  return layers.map((layer, i) => {
    const text = replies[i] && replies[i].textKey;
    const fonts = [];
    for (const range of (text && text.textStyleRange) || []) {
      const style = range.textStyle || {};
      // Photoshop's placeholder for an empty selection is never a real font.
      if ((style.fontPostScriptName || style.fontName) && style.fontPostScriptName !== "AdobeInvisFont")
        fonts.push({ ps: style.fontPostScriptName || undefined, family: style.fontName || undefined, style: style.fontStyleName || undefined });
    }
    return { layer, fonts: uniqueFonts(fonts) };
  });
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
const sameName = (a, b) => !!a && !!b && a.toLowerCase() === b.toLowerCase();

async function updateTextLayers(doc) {
  if (!app.activeDocument || app.activeDocument.id !== doc.id) return;
  try {
    await core.executeAsModal(() => action.batchPlay([{ _obj: "updateLayouts", _options: quiet }], {}),
      { commandName: "Update text layers for activated fonts" });
  } catch (_) { /* another modal operation is running; the layers update when they are next edited */ }
}

/**
 * Sets the activated font on the text layers that use a font only by another name. A layer that mixes fonts can't be
 * changed through Photoshop's API without losing its other formatting, so those are left and counted.
 */
async function useMatches(doc, replacements) {
  const layers = await layerFonts(doc);
  let changed = 0, mixed = 0;
  await core.executeAsModal(async () => {
    for (const { layer, fonts } of layers) {
      const targets = fonts.filter(f => f.ps && replacements[f.ps]);
      if (!targets.length) continue;
      if (fonts.length > 1) { mixed++; continue; }
      layer.textItem.characterStyle.font = replacements[targets[0].ps];
      changed++;
    }
  }, { commandName: "Use fonts activated by WBFonts" });
  let text = `Changed ${changed} text layer(s) to the activated font(s).`;
  if (mixed) text += ` ${mixed} layer(s) use several fonts; change those with Type › Manage Missing Fonts.`;
  return text;
}

function activeDoc() {
  try { return app.activeDocument || null; } catch (_) { return null; }
}

// The fonts of the document read last, so the panel can re-check them often without reading every text layer again.
let cache = { id: null, fonts: [], at: 0 };
async function usedFonts(doc, fresh) {
  if (!fresh && cache.id === doc.id && Date.now() - cache.at < 30000) return cache.fonts;
  const fonts = uniqueFonts([].concat(...(await layerFonts(doc)).map(l => l.fonts)));
  cache = { id: doc.id, fonts, at: Date.now() };
  return fonts;
}

/**
 * What the panel shows for each font, from WBFonts' answers and the fonts Photoshop lists, and the switch it can offer.
 * Photoshop normally picks up fonts activated while it runs, OpenType PS (CFF) ones included (Photoshop 2027). Only a
 * CFF font that is active in WBFonts but still missing from Photoshop's list after waiting is reported as needing a
 * restart.
 */
function describe(results, seen) {
  const has = ps => !!ps && seen.has(ps);
  const replacements = {};
  const fonts = results.map(r => {
    const font = { label: label(r), status: r.status };
    if (r.conflict) {
      // Another program has a different file loaded under the same names; Photoshop may use that one.
      font.status = "conflict";
      font.note = r.conflict.type1 ? "Another copy loaded (Type 1)" : "Another copy loaded";
      font.detail = r.conflict.text;
    } else if (r.status === "found") font.status = "inactive";
    else if (r.status === "notFound") { if (has(r.ps)) font.status = "inApp"; } // comes with Photoshop
    else if (r.status === "activated" || r.status === "available") {
      if (has(r.ps)) { /* Photoshop has it: fine */ }
      else if (r.type1) font.status = "type1";
      else if (r.matchPs && !sameName(r.matchPs, r.ps) && has(r.matchPs)) {
        // WBFonts has this font under another PostScript name; Photoshop won't use it until the text is switched to it.
        font.status = "otherName";
        font.note = `Active as ${r.matchPs}`;
        replacements[r.ps] = r.matchPs;
      } else if (r.cff) { font.status = "restart"; font.note = "Restart Photoshop to use it"; }
      else font.status = "notListed";
    }
    return font;
  });
  return { fonts, replacements };
}

function view(doc, fonts, replacements, lead) {
  const result = { document: doc.title || doc.name, fonts, ...summarize(fonts, "Photoshop", lead) };
  const renamed = Object.keys(replacements).length;
  if (renamed) result.action = {
    label: renamed === 1 ? "Use the activated font" : "Use the activated fonts",
    run: () => useMatches(doc, replacements),
  };
  return result;
}

/** What the active document's fonts are now, without changing anything (the panel calls this every few seconds). */
async function peek(fresh) {
  const doc = activeDoc();
  if (!doc) return { document: null, text: "No document open.", kind: "idle", fonts: [] };
  const used = await usedFonts(doc, fresh);
  if (!used.length) return { document: doc.title || doc.name, text: "This document has no text layers.", kind: "ok", fonts: [] };
  const installed = await installedFonts();
  let reply;
  try { reply = await bridge.resolve(used); }
  catch (error) { return offline(doc, used, installed, error); }
  const { fonts, replacements } = describe(reply.results || [], installed);
  return view(doc, fonts, replacements, "");
}

function offline(doc, used, installed, error) {
  const fonts = used.map(f => ({ label: label(f), status: f.ps && installed.has(f.ps) ? "inApp" : "missing" }));
  const missing = fonts.filter(f => f.status === "missing").length;
  return {
    document: doc.title || doc.name, fonts,
    text: errorText(error) + (missing ? ` Photoshop is missing ${missing} of this document's ${used.length} font(s).` : ""),
    kind: missing ? "error" : "idle",
  };
}

/** Activates what WBFonts has of the active document's fonts, then reports like peek. */
async function check() {
  const doc = activeDoc();
  if (!doc) return { document: null, text: "Open a document to check its fonts.", kind: "idle", fonts: [] };
  const used = await usedFonts(doc, true);
  if (!used.length) return { document: doc.title || doc.name, text: "This document has no text layers.", kind: "ok", fonts: [] };

  const installed = await installedFonts();
  // Every font goes to WBFonts, not only the ones Photoshop lacks: Photoshop keeps listing a font that was turned off
  // while it ran, then fails to draw it ("Selected font failed…"). WBFonts knows whether the font is really active.
  let reply;
  try { reply = await bridge.activate(doc.title || doc.name, used); }
  catch (error) { return offline(doc, used, installed, error); }
  const results = reply.results || [];

  // Photoshop picks up new fonts (TrueType and OpenType PS alike) a moment after Windows announces them; one it listed
  // already (stale) needs the same moment to load its file again. It looks fonts up by exact PostScript name, so wait
  // for the names WBFonts chose. One still missing after the wait is reported by describe() (a restart, for CFF).
  let seen = installed;
  const expected = results.filter(r => r.status === "activated" && r.matchPs).map(r => r.matchPs);
  if (expected.length) {
    for (let i = 0; i < 40 && expected.some(ps => !seen.has(ps)); i++) {
      await delay(500);
      seen = await installedFonts();
    }
    await delay(500);
    await updateTextLayers(doc);
  }
  const { fonts, replacements } = describe(results, seen);
  const activated = fonts.filter(f => f.status === "activated").length;
  return view(doc, fonts, replacements, activated ? `Activated ${activated} font(s).` : "");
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

panel.start({ client: "photoshop", setup, check, peek, docKey: () => { const doc = activeDoc(); return doc ? doc.id : null; } });
