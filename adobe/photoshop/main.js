// WBFonts for Photoshop: activates the fonts a document's text layers use, from your WBFonts libraries.
//
// On open (and from the panel or Plugins menu) it lists the fonts the text layers use, asks WBFonts to activate the
// ones in your libraries that aren't active, waits until Photoshop sees them, then updates the text layers
// (Type > Update All Text Layers). A font WBFonts has only under another PostScript name can be switched to, on request.
const { app, action, core } = require("photoshop");
const { Bridge, uniqueFonts, delay, errorText } = require("./bridge.js");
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

async function check() {
  const doc = app.activeDocument;
  if (!doc) return { text: "Open a document to check its fonts.", kind: "idle", fonts: [] };
  const name = doc.title || doc.name;
  const used = uniqueFonts([].concat(...(await layerFonts(doc)).map(l => l.fonts)));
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
  const activated = results.filter(r => r.status === "activated").length;

  // Photoshop picks up new fonts a moment after Windows announces them; one it listed already (stale) needs the same
  // moment to load its file again. It looks fonts up by exact PostScript name, so wait for the names WBFonts chose.
  let seen = installed;
  const expected = results.filter(r => r.status === "activated" && r.matchPs).map(r => r.matchPs);
  if (activated) {
    for (let i = 0; i < 40 && expected.some(ps => !seen.has(ps)); i++) {
      await delay(500);
      seen = await installedFonts();
    }
    await delay(500);
    await updateTextLayers(doc);
  }

  const replacements = {};
  const fonts = results.map(r => {
    const font = { label: label(r), status: r.status };
    const usable = r.status === "activated" || r.status === "available";
    if (r.status === "notFound" && r.ps && seen.has(r.ps)) font.status = "inApp"; // comes with Photoshop
    else if (usable && r.ps && !seen.has(r.ps)) {
      if (r.type1) { font.status = "type1"; }
      else if (r.matchPs && !sameName(r.matchPs, r.ps) && seen.has(r.matchPs)) {
        // WBFonts has this font under another PostScript name; Photoshop won't use it until the text is switched to it.
        font.status = "otherName";
        font.note = `Activated as ${r.matchPs}`;
        replacements[r.ps] = r.matchPs;
      } else font.status = "notListed";
    }
    return font;
  });
  const good = s => s === "activated" || s === "available" || s === "inApp";
  const renamed = fonts.filter(f => f.status === "otherName").length;
  const problems = fonts.filter(f => !good(f.status) && f.status !== "otherName").length;
  const done = fonts.filter(f => f.status === "activated").length;
  let text = done ? `Activated ${done} font(s).` : (renamed || problems ? "" : `All ${fonts.length} font(s) are available.`);
  if (renamed) text += ` ${renamed} font(s) are in WBFonts under a different name; Photoshop needs the text switched to them.`;
  if (problems) text += ` ${problems} font(s) can't be used; see below.`;
  const result = { document: name, text: text.trim(), kind: renamed || problems ? "warn" : "ok", fonts };
  if (renamed) result.action = {
    label: renamed === 1 ? "Use the activated font" : "Use the activated fonts",
    run: () => useMatches(doc, replacements),
  };
  return result;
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
