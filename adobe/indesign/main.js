// WBFonts for InDesign: activates the fonts a document uses that InDesign reports missing, from your WBFonts libraries.
//
// After a document opens (and from the panel or Plugins menu) it sends the document's fonts to WBFonts, which activates
// the ones in your libraries that aren't active; then it asks InDesign to look for new fonts and checks again until
// they are found. A font WBFonts has only under another name can be switched to, on request.
const indesign = require("indesign");
const { app } = indesign;
const { Bridge, uniqueFonts, delay, errorText } = require("./bridge.js");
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

async function check() {
  if (!app.documents.length) return { text: "Open a document to check its fonts.", kind: "idle", fonts: [] };
  const doc = app.activeDocument;
  const name = doc.name;
  const all = items(doc.fonts);
  const used = uniqueFonts(all.map(describe));
  if (!used.length) return { document: name, text: "This document uses no fonts.", kind: "ok", fonts: [] };
  const missingNow = () => new Set(uniqueFonts(items(doc.fonts).filter(isMissing).map(describe)).map(f => label(f).toLowerCase()));
  let missing = missingNow();

  // Every font goes to WBFonts, not only the ones InDesign reports missing: a font turned off while InDesign ran can
  // still be listed as installed. WBFonts knows whether it is really active.
  let reply;
  try { reply = await bridge.activate(name, used.map(({ idName, ...font }) => font)); }
  catch (error) {
    return {
      document: name,
      text: errorText(error) + (missing.size ? ` InDesign reports ${missing.size} font(s) missing.` : ""),
      kind: missing.size ? "error" : "idle",
      fonts: used.map(f => ({ label: label(f), status: missing.has(label(f).toLowerCase()) ? "missing" : "inApp" })),
    };
  }
  const results = reply.results || [];
  const activated = results.filter(r => r.status === "activated").length;

  // InDesign can be slow to notice new fonts; ask it to look, then check again for a while.
  if (activated) {
    const before = missing.size;
    for (let i = 0; i < 20; i++) {
      try { if (typeof app.updateFonts === "function") app.updateFonts(); } catch (_) { }
      await delay(i === 0 ? 300 : 1000);
      missing = missingNow();
      if (missing.size <= Math.max(0, before - activated)) break;
    }
    try { if (typeof doc.recompose === "function") doc.recompose(); } catch (_) { }
  }

  const replacements = {};
  const idNames = new Map(used.map(f => [label(f).toLowerCase(), f.idName]));
  const fonts = results.map(r => {
    const font = { label: label(r), status: r.status };
    const stillMissing = missing.has(label(r).toLowerCase());
    if (r.status === "notFound" && !stillMissing) font.status = "inApp"; // comes with InDesign or Adobe Fonts
    else if ((r.status === "activated" || r.status === "available") && stillMissing) {
      const differs = r.matchPs && r.ps ? !sameName(r.matchPs, r.ps)
        : !(sameName(r.matchFamily, r.family) && sameName(r.matchStyle, r.style));
      if (r.type1) font.status = "type1";
      else if (differs && r.matchFamily && idNames.get(label(r).toLowerCase())) {
        // WBFonts has this font under another name; InDesign won't use it until the text is switched to it.
        font.status = "otherName";
        font.note = `Activated as ${r.matchPs || r.matchFamily + " " + r.matchStyle}`;
        replacements[idNames.get(label(r).toLowerCase())] = `${r.matchFamily}\t${r.matchStyle}`;
      } else font.status = "notListed";
    }
    return font;
  });
  const good = s => s === "activated" || s === "available" || s === "inApp";
  const renamed = fonts.filter(f => f.status === "otherName").length;
  const problems = fonts.filter(f => !good(f.status) && f.status !== "otherName").length;
  const done = fonts.filter(f => f.status === "activated").length;
  let text = done ? `Activated ${done} font(s).` : (renamed || problems ? "" : `All ${fonts.length} font(s) are available.`);
  if (renamed) text += ` ${renamed} font(s) are in WBFonts under a different name; InDesign needs the text switched to them.`;
  if (problems) text += ` ${problems} font(s) can't be used; see below.`;
  const result = { document: name, text: text.trim(), kind: renamed || problems ? "warn" : "ok", fonts };
  if (renamed) result.action = {
    label: renamed === 1 ? "Use the activated font" : "Use the activated fonts",
    run: async () => useMatches(doc, replacements),
  };
  return result;
}

function setup(onOpened) {
  // afterOpen fires for the document and again for its window; wait for both, and for the open to finish.
  let timer = null;
  app.addEventListener("afterOpen", () => { clearTimeout(timer); timer = setTimeout(onOpened, 800); });
}

panel.start({ client: "indesign", setup, check });
