// The WBFonts font bridge client, shared by the Photoshop and InDesign plug-ins.
//
// WBFonts listens on this PC only while it runs (see WBFonts.Core.Bridge.FontBridge). The port and a key are in
// bridge.json in its data folder; the first message on the WebSocket must be "hello" with that key. WBFonts writes
// the data folder into wbfonts.json in this package when it builds it, so a moved data folder (WBFONTS_DATA) works.
const { storage } = require("uxp");
const fs = storage.localFileSystem;
const os = require("os");

const env = typeof process !== "undefined" && process.env ? process.env : {};
const fileUrl = path => "file:" + path.replace(/\\/g, "/").replace(/^([A-Za-z]:)/, "/$1");
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const errorText = error => (error && error.message) ? error.message : String(error);

let folderPromise;
/** WBFonts' data folder: from wbfonts.json in this package, else %WBFONTS_DATA%, else %LOCALAPPDATA%\WBFonts. */
function dataFolder() {
  if (!folderPromise) folderPromise = (async () => {
    try {
      const entry = await (await fs.getPluginFolder()).getEntry("wbfonts.json");
      const config = JSON.parse(await entry.read());
      if (config && config.dataFolder) return config.dataFolder;
    } catch (_) { /* not built by WBFonts (loaded with the UXP Developer Tool): use the usual place */ }
    if (env.WBFONTS_DATA) return env.WBFONTS_DATA;
    const local = env.LOCALAPPDATA || (os.homedir() + "\\AppData\\Local");
    return local + "\\WBFonts";
  })();
  return folderPromise;
}

async function readBridgeFile() {
  const folder = await dataFolder();
  let text;
  try { text = await (await fs.getEntryWithUrl(fileUrl(folder + "\\bridge.json"))).read(); }
  catch (_) { throw new Error("WBFonts isn't running. Start WBFonts, then try again."); }
  const info = JSON.parse(text);
  if (!info || !info.port || !info.token) throw new Error("WBFonts' bridge.json is not readable.");
  return info;
}

// One line per event in <data folder>\adobe-plugins.log, so a problem can be followed after the fact.
let logEntry;
async function log(client, text) {
  try {
    if (!logEntry) {
      const folder = await dataFolder();
      logEntry = await fs.createEntryWithUrl(fileUrl(folder + "\\adobe-plugins.log"), { overwrite: false }).catch(() => fs.getEntryWithUrl(fileUrl(folder + "\\adobe-plugins.log")));
    }
    await logEntry.write(`${new Date().toISOString()} [${client}] ${text}\r\n`, { append: true });
  } catch (_) { /* logging is best effort */ }
}

class Bridge {
  constructor(client) {
    this.client = client;
    this.socket = null;
    this.connecting = null;
    this.nextId = 1;
    this.waiting = new Map();
  }

  /** Opens (or reuses) the connection; tries localhost first, then 127.0.0.1. */
  connect() {
    if (this.socket && this.socket.readyState === 1) return Promise.resolve(this.socket);
    if (!this.connecting) {
      this.connecting = (async () => {
        const info = await readBridgeFile();
        let lastError;
        for (const host of ["localhost", "127.0.0.1"]) {
          try { return await this.open(`ws://${host}:${info.port}`, info.token); }
          catch (error) { lastError = error; }
        }
        throw lastError || new Error("Can't connect to WBFonts.");
      })().finally(() => { this.connecting = null; });
    }
    return this.connecting;
  }

  open(url, token) {
    return new Promise((resolve, reject) => {
      let ws;
      try { ws = new WebSocket(url); } catch (error) { reject(error); return; }
      let ready = false;
      const fail = error => { clearTimeout(timer); try { ws.close(); } catch (_) { } reject(error); };
      const timer = setTimeout(() => fail(new Error("WBFonts didn't answer.")), 3000);
      ws.onopen = () => ws.send(JSON.stringify({ id: 0, op: "hello", token, client: this.client }));
      ws.onmessage = event => {
        let message;
        try { message = JSON.parse(event.data); } catch (_) { return; }
        if (!ready) {
          if (message.id !== 0 || !message.ok) { fail(new Error(message.error || "WBFonts refused the connection.")); return; }
          ready = true;
          clearTimeout(timer);
          this.socket = ws;
          this.version = message.version;
          resolve(ws);
          return;
        }
        const pending = this.waiting.get(message.id);
        if (pending) { this.waiting.delete(message.id); pending(message); }
      };
      ws.onerror = () => { if (!ready) fail(new Error("Can't connect to WBFonts. Is it running?")); };
      ws.onclose = () => {
        if (!ready) { fail(new Error("WBFonts closed the connection.")); return; }
        if (this.socket === ws) this.socket = null;
        for (const pending of this.waiting.values()) pending({ ok: false, error: "The connection to WBFonts closed." });
        this.waiting.clear();
      };
    });
  }

  async request(op, body, timeoutMs = 60000) {
    const ws = await this.connect();
    const id = this.nextId++;
    const reply = await new Promise(resolve => {
      const timer = setTimeout(() => { this.waiting.delete(id); resolve({ ok: false, error: "WBFonts took too long to answer." }); }, timeoutMs);
      this.waiting.set(id, message => { clearTimeout(timer); resolve(message); });
      ws.send(JSON.stringify(Object.assign({ id, op }, body)));
    });
    if (!reply.ok) throw new Error(reply.error || `WBFonts couldn't ${op} the fonts.`);
    return reply;
  }

  /** fonts: [{ ps, family, style }]. Changes nothing; says what WBFonts has for each. */
  resolve(fonts) { return this.request("resolve", { fonts }); }

  /** Activates (Temporary) what WBFonts has of fonts for the named document. */
  activate(document, fonts) { return this.request("activate", { document, fonts }); }
}

/** Removes duplicates (by PostScript name, else family + style). */
function uniqueFonts(fonts) {
  const seen = new Set();
  return fonts.filter(f => {
    const key = (f.ps || `${f.family}|${f.style}`).toLowerCase();
    if (!key || seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

/**
 * One sentence (and how it should look) for a document's fonts as the panel lists them, after an optional lead such as
 * "Activated 2 font(s).".
 */
function summarize(fonts, appName, lead) {
  const count = status => fonts.filter(f => f.status === status).length;
  const inactive = count("inactive"), restart = count("restart"), renamed = count("otherName");
  const conflicts = fonts.filter(f => f.status === "conflict");
  const problems = fonts.filter(f => !["activated", "available", "inApp", "inactive", "restart", "otherName", "conflict"].includes(f.status)).length;
  const parts = [];
  if (lead) parts.push(lead);
  // The full sentence for the first clash (it names the program), and a count for the rest.
  if (conflicts.length) parts.push((conflicts[0].detail ? conflicts[0].detail.replace("apps may", `${appName} may`) : "Another copy of a font is loaded") + "." +
    (conflicts.length > 1 ? ` ${conflicts.length - 1} more font(s) have another copy loaded.` : ""));
  if (inactive) parts.push(`${inactive} font(s) are in WBFonts but not active.`);
  if (restart) parts.push(`${restart} OpenType PS font(s) need ${appName} restarted: save your work, quit ${appName} and open it again.`);
  if (renamed) parts.push(`${renamed} font(s) are in WBFonts under a different name; ${appName} needs the text switched to them.`);
  if (problems) parts.push(`${problems} font(s) can't be used; see below.`);
  if (!parts.length || (parts.length === 1 && lead)) parts.push(`All ${fonts.length} font(s) are available.`);
  return { text: parts.join(" "), kind: inactive || restart || renamed || problems || conflicts.length ? "warn" : "ok" };
}

const statusLabels = {
  found: "In WBFonts",
  available: "Already active",
  activated: "Activated",
  turnedOffInWindows: "Turned off in Windows",
  fileMissing: "Font file missing",
  notFound: "Not in WBFonts",
  inApp: "Comes with the app",
  otherName: "Different name in WBFonts",
  conflict: "Another copy loaded",
  inactive: "Not active",
  restart: "Restart the app to use it",
  notListed: "Not in the app's list yet",
  type1: "Type 1: Adobe apps can't use it",
  missing: "Missing",
};

module.exports = { Bridge, uniqueFonts, statusLabels, summarize, log, delay, errorText };
