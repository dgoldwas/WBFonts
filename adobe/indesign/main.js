// WBFonts for InDesign: activates the fonts a document uses that InDesign reports missing, from your WBFonts libraries.
//
// After a document opens (and from the panel or Plugins menu) it sends the document's fonts to WBFonts, which activates
// the ones in your libraries that aren't active; then it asks InDesign to look for new fonts and checks again until
// they are found. A font WBFonts has only under another name can be switched to, on request.
const indesign = require("indesign");
const { app } = indesign;
const { Bridge, uniqueFonts, delay, errorText, summarize } = require("./bridge.js");
const panel = require("./panel.js");

const bridge = new Bridge("indesign");
const FontStatus = indesign.FontStatus || {};

const same = (value, name) => value === FontStatus[name] || String(value) === name || String(value) === String(FontStatus[name]);
const isMissing = font => same(font.status, "NOT_AVAILABLE") || same(font.status, "SUBSTITUTED");

function items(collection) {
  const list = [];
  for (let i = 0; i < collection.length; i++) list.push(collection.item(i));
  return list;
}

/** A font's names. Missing fonts often have no PostScript name, so "Family\tStyle" (its name) is used too. */
function describe(font) {
  const [nameFamily, nameStyle] = String(font.name || "").split("\t");
  const ps = font.postscriptName || undefined;
  return { ps, family: font.fontFamily || nameFamily || undefined, style: font.fontStyleName || nameStyle || undefined, idName: font.name };
}

const label = f => f.ps || [f.family, f.style].filter(Boolean).join(" ");

const sameName = (a, b) => !!a && !!b && a.toLowerCase() === b.toLowerCase();

/** Sets a style's or the text's applied font from one InDesign font name ("Family\tStyle") to another. */
function useMatches(doc, replacements) {
  let styles = 0;
  for (const collection of [doc.allParagraphStyles, doc.allCharacterStyles]) {
    for (const style of collection || []) {
      try {
        const applied = style.appliedFont;
        const current = typeof applied === "string" ? applied : applied && applied.name;
        if (current && replacements[current]) { style.appliedFont = replacements[current]; styles++; }
      } catch (_) { /* [No paragraph style] and similar can't be changed */ }
    }
  }
  let ranges = 0;
  const NothingEnum = indesign.NothingEnum;
  for (const [from, to] of Object.entries(replacements)) {
    app.findTextPreferences = NothingEnum.NOTHING;
    app.changeTextPreferences = NothingEnum.NOTHING;
    app.findTextPreferences.appliedFont = from;
    app.changeTextPreferences.appliedFont = to;
    const found = doc.changeText();
    ranges += found ? found.length : 0;
  }
  app.findTextPreferences = NothingEnum.NOTHING;
  app.changeTextPreferences = NothingEnum.NOTHING;
  return `Switched ${ranges} text range(s) and ${styles} style(s) to the activated font(s).`;
}

function activeDoc() {
  try { return app.documents.length ? app.activeDocument : null; } catch (_) { return null; }
}

/** The document's fonts, the ones InDesign calls missing (by label), and each font's InDesign name ("Family\tStyle"). */
function documentFonts(doc) {
  const all = items(doc.fonts);
  const used = uniqueFonts(all.map(describe));
  const missing = new Set(uniqueFonts(all.filter(isMissing).map(describe)).map(f => label(f).toLowerCase()));
  const idNames = new Map(used.map(f => [label(f).toLowerCase(), f.idName]));
  return { used, missing, idNames };
}

const forBridge = used => used.map(({ idName, ...font }) => font);

/** What the panel shows for each font, from WBFonts' answers and what InDesign calls missing, and the switch it can offer. */
function describeResults(results, missing, idNames) {
  const replacements = {};
  const fonts = results.map(r => {
    const font = { label: label(r), status: r.status };
    const key = label(r).toLowerCase();
    const isMissingHere = missing.has(key);
    if (r.conflict) {
      // Another program has a different file loaded under the same names; InDesign may use that one.
      font.status = "conflict";
      font.note = r.conflict.type1 ? "Another copy loaded (Type 1)" : "Another copy loaded";
      font.detail = r.conflict.text;
    } else if (r.status === "found") font.status = "inactive";
    else if (r.status === "notFound") { if (!isMissingHere) font.status = "inApp"; } // comes with InDesign or Adobe Fonts
    else if ((r.status === "activated" || r.status === "available") && isMissingHere) {
      const differs = r.matchPs && r.ps ? !sameName(r.matchPs, r.ps)
        : !(sameName(r.matchFamily, r.family) && sameName(r.matchStyle, r.style));
      if (r.type1) font.status = "type1";
      else if (differs && r.matchFamily && idNames.get(key)) {
        // WBFonts has this font under another name; InDesign won't use it until the text is switched to it.
        font.status = "otherName";
        font.note = `Active as ${r.matchPs || r.matchFamily + " " + r.matchStyle}`;
        replacements[idNames.get(key)] = `${r.matchFamily}\t${r.matchStyle}`;
      } else font.status = "notListed";
    }
    return font;
  });
  return { fonts, replacements };
}

function view(doc, fonts, replacements, lead) {
  const result = { document: doc.name, fonts, ...summarize(fonts, "InDesign", lead) };
  const renamed = Object.keys(replacements).length;
  if (renamed) result.action = {
    label: renamed === 1 ? "Use the activated font" : "Use the activated fonts",
    run: async () => useMatches(doc, replacements),
  };
  return result;
}

function offline(doc, used, missing, error) {
  const fonts = used.map(f => ({ label: label(f), status: missing.has(label(f).toLowerCase()) ? "missing" : "inApp" }));
  return {
    document: doc.name, fonts,
    text: errorText(error) + (missing.size ? ` InDesign reports ${missing.size} font(s) missing.` : ""),
    kind: missing.size ? "error" : "idle",
  };
}

/** What the active document's fonts are now, without changing anything (the panel calls this every few seconds). */
async function peek() {
  const doc = activeDoc();
  if (!doc) return { document: null, text: "No document open.", kind: "idle", fonts: [] };
  const { used, missing, idNames } = documentFonts(doc);
  if (!used.length) return { document: doc.name, text: "This document uses no fonts.", kind: "ok", fonts: [] };
  let reply;
  try { reply = await bridge.resolve(forBridge(used)); }
  catch (error) { return offline(doc, used, missing, error); }
  const { fonts, replacements } = describeResults(reply.results || [], missing, idNames);
  return view(doc, fonts, replacements, "");
}

/** Activates what WBFonts has of the active document's fonts, then reports like peek. */
async function check() {
  const doc = activeDoc();
  if (!doc) return { document: null, text: "Open a document to check its fonts.", kind: "idle", fonts: [] };
  let { used, missing, idNames } = documentFonts(doc);
  if (!used.length) return { document: doc.name, text: "This document uses no fonts.", kind: "ok", fonts: [] };

  // Every font goes to WBFonts, not only the ones InDesign reports missing: a font turned off while InDesign ran can
  // still be listed as installed. WBFonts knows whether it is really active.
  let reply;
  try { reply = await bridge.activate(doc.name, forBridge(used)); }
  catch (error) { return offline(doc, used, missing, error); }
  const results = reply.results || [];
  const activated = results.filter(r => r.status === "activated").length;

  // InDesign can be slow to notice new fonts; ask it to look, then check again for a while.
  if (activated) {
    const before = missing.size;
    for (let i = 0; i < 20; i++) {
      try { if (typeof app.updateFonts === "function") app.updateFonts(); } catch (_) { }
      await delay(i === 0 ? 300 : 1000);
      missing = documentFonts(doc).missing;
      if (missing.size <= Math.max(0, before - activated)) break;
    }
    try { if (typeof doc.recompose === "function") doc.recompose(); } catch (_) { }
  }
  const { fonts, replacements } = describeResults(results, missing, idNames);
  const done = fonts.filter(f => f.status === "activated").length;
  return view(doc, fonts, replacements, done ? `Activated ${done} font(s).` : "");
}

function setup(onOpened) {
  // afterOpen fires for the document and again for its window; wait for both, and for the open to finish.
  let timer = null;
  app.addEventListener("afterOpen", () => { clearTimeout(timer); timer = setTimeout(onOpened, 800); });
}

panel.start({
  client: "indesign", setup, check, peek,
  docKey: () => { const doc = activeDoc(); if (!doc) return null; try { return doc.id; } catch (_) { return doc.name; } },
});
