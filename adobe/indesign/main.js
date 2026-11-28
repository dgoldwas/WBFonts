// WBFonts for InDesign: activates the fonts a document uses that InDesign reports missing, from your WBFonts libraries.
//
// After a document opens (and from the panel or Plugins menu) it takes the document's fonts whose status is not
// available (Missing or Substituted), asks WBFonts to activate them, asks InDesign to look for new fonts, and checks
// again until they are found.
const indesign = require("indesign");
const { app } = indesign;
const { Bridge, uniqueFonts, summary, delay } = require("./bridge.js");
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
  const missing = missingFonts(doc);
  if (!missing.length) return { document: name, text: "All fonts are available.", kind: "ok", fonts: [] };

  const reply = await bridge.activate(name, missing);
  const results = reply.results || [];
  const fonts = results.map(r => ({ label: label(r), status: r.status }));
  const expected = results.filter(r => r.status === "activated" || r.status === "available").length;

  // InDesign can be slow to notice new fonts; ask it to look, then check again for a while.
  let left = missing.length;
  if (expected) {
    for (let i = 0; i < 20; i++) {
      try { if (typeof app.updateFonts === "function") app.updateFonts(); } catch (_) { }
      await delay(i === 0 ? 300 : 1000);
      left = missingFonts(doc).length;
      if (left <= missing.length - expected) break;
    }
    try { if (typeof doc.recompose === "function") doc.recompose(); } catch (_) { }
  }
  let text = summary(reply) + ".";
  if (left) text += ` InDesign still reports ${left} font(s) missing.`;
  return { document: name, text, kind: left ? "warn" : "ok", fonts };
}

function setup(onOpened) {
  // afterOpen fires for the document and again for its window; wait for both, and for the open to finish.
  let timer = null;
  app.addEventListener("afterOpen", () => { clearTimeout(timer); timer = setTimeout(onOpened, 800); });
}

panel.start({ client: "indesign", setup, check });
