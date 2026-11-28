// WBFonts for InDesign: activates the fonts a document uses that InDesign reports missing, from your WBFonts libraries.
//
// After a document opens (and from the panel or Plugins menu) it takes the document's fonts whose status is not
// available (Missing or Substituted), asks WBFonts to activate them, asks InDesign to look for new fonts, and checks
// again until they are found.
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
  return { ps, family: font.fontFamily || nameFamily || undefined, style: font.fontStyleName || nameStyle || undefined };
}

function missingFonts(doc) {
  return uniqueFonts(items(doc.fonts).filter(isMissing).map(describe));
}

const label = f => f.ps || [f.family, f.style].filter(Boolean).join(" ");

async function check() {
  if (!app.documents.length) return { text: "Open a document to check its fonts.", kind: "idle", fonts: [] };
  const doc = app.activeDocument;
  const name = doc.name;
  const all = items(doc.fonts);
  const missing = uniqueFonts(all.filter(isMissing).map(describe));
  const used = uniqueFonts(all.map(describe));
  if (!used.length) return { document: name, text: "This document uses no fonts.", kind: "ok", fonts: [] };
  const missingKeys = new Set(missing.map(f => label(f).toLowerCase()));

  // Every font goes to WBFonts, not only the ones InDesign reports missing: a font turned off while InDesign ran can
  // still be listed as installed. WBFonts knows whether it is really active.
  let reply;
  try { reply = await bridge.activate(name, used); }
  catch (error) {
    return {
      document: name,
      text: errorText(error) + (missing.length ? ` InDesign reports ${missing.length} font(s) missing.` : ""),
      kind: missing.length ? "error" : "idle",
      fonts: used.map(f => ({ label: label(f), status: missingKeys.has(label(f).toLowerCase()) ? "missing" : "inApp" })),
    };
  }
  const results = reply.results || [];
  // A font WBFonts doesn't have may come with InDesign or Adobe Fonts; it is fine while InDesign doesn't call it missing.
  const status = r => (r.status === "notFound" && !missingKeys.has(label(r).toLowerCase())) ? "inApp" : r.status;
  const fonts = results.map(r => ({ label: label(r), status: status(r) }));
  const activated = results.filter(r => r.status === "activated").length;

  // InDesign can be slow to notice new fonts; ask it to look, then check again for a while.
  let left = missing.length;
  if (activated) {
    const cannot = fonts.filter(f => missingKeys.has(f.label.toLowerCase()) && f.status !== "activated" && f.status !== "available").length;
    for (let i = 0; i < 20; i++) {
      try { if (typeof app.updateFonts === "function") app.updateFonts(); } catch (_) { }
      await delay(i === 0 ? 300 : 1000);
      left = missingFonts(doc).length;
      if (left <= cannot) break;
    }
    try { if (typeof doc.recompose === "function") doc.recompose(); } catch (_) { }
  }
  const problems = fonts.filter(f => f.status !== "activated" && f.status !== "available" && f.status !== "inApp").length;
  let text = activated
    ? `Activated ${activated} font(s)` + (problems ? `; ${problems} can't be found.` : ".")
    : problems ? `${problems} of ${fonts.length} font(s) can't be found in WBFonts or InDesign.` : `All ${fonts.length} font(s) are available.`;
  if (left > problems) text += ` InDesign still reports ${left} font(s) missing; try again in a moment.`;
  return { document: name, text, kind: problems || left ? "warn" : "ok", fonts };
}

function setup(onOpened) {
  // afterOpen fires for the document and again for its window; wait for both, and for the open to finish.
  let timer = null;
  app.addEventListener("afterOpen", () => { clearTimeout(timer); timer = setTimeout(onOpened, 800); });
}

panel.start({ client: "indesign", setup, check });
