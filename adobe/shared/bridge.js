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

/** A short sentence for an activate reply: what was done and what is still missing. */
function summary(reply) {
  const results = reply.results || [];
  const count = status => results.filter(r => r.status === status).length;
  const parts = [];
  const activated = count("activated");
  if (activated) parts.push(`${activated} activated`);
  if (count("available")) parts.push(`${count("available")} already active`);
  const notFound = count("notFound");
  if (notFound) parts.push(`${notFound} not in WBFonts`);
  const other = count("fileMissing") + count("turnedOffInWindows");
  if (other) parts.push(`${other} can't be activated`);
  return parts.length ? parts.join(", ") : "Nothing to do";
}

const statusLabels = {
  found: "In WBFonts",
  available: "Already active",
  activated: "Activated",
  turnedOffInWindows: "Turned off in Windows",
  fileMissing: "Font file missing",
  notFound: "Not in WBFonts",
};

module.exports = { Bridge, uniqueFonts, summary, statusLabels, log, delay, errorText };
