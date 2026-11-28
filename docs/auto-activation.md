# Finding and activating a document's fonts

WBFonts can make the fonts an Adobe document needs active before (or while) the document is open. There are two parts.

## 1. Activate fonts for document (built)

File › Activate fonts for document… (or drop the file on the window) reads the font names a document stores, finds
them in the catalogue and activates the ones in your libraries (Temporary), then offers to open the document. The app
then finds the fonts ready and shows no Missing Fonts dialog.

| Format | Where the names come from | Notes |
|---|---|---|
| `.indd`, `.ai`, `.pdf` | XMP `xmpTPg:Fonts` (`stFnt:fontName`, `fontFamily`, `fontFace`) | Written when the file is saved |
| `.idml` | `Resources/Fonts.xml`, narrowed to families named by `AppliedFont` in stories, spreads and styles | Styles are not narrowed: a missing font is worse than an extra one |
| `.psd`, `.psb` | Text layer engine data `/FontSet … /Name (UTF-16)`, and `fontPostScriptName` descriptors | Photoshop lists its default font (Myriad Pro) too; linked smart objects are not read |
| `.eps`, older `.ai` | `%%DocumentFonts:` / `%%DocumentNeededFonts:` | |

Code: `WBFonts.Core.Fonts.DocumentFonts` (reading), `WBFonts.Core.Library.FontFinder` (matching and activating).
Matching: exact PostScript name, then the name's letters and digits only, then family + style (Roman/Book/Normal =
Regular, Oblique = Italic). Nothing is activated on a looser guess. Among duplicates: already active, then not missing,
then not Type 1, then newest version, then your own libraries before Windows or Adobe.

## 2. The local connection (built) and Adobe plug-ins (next)

`WBFonts.Core.Bridge.FontBridge`: a WebSocket on 127.0.0.1 (port 48620, or the next free one) while WBFonts runs. The
port and a random key are in `bridge.json` in the data folder (`%LOCALAPPDATA%\WBFonts` unless `WBFONTS_DATA` is set).
A client's first message must be `hello` with the key; upgrades with an `http(s)` Origin (web pages) are refused.

```json
→ { "id": 1, "op": "hello", "token": "…", "client": "photoshop" }
← { "id": 1, "ok": true, "app": "WBFonts", "version": "…", "protocol": 1 }
→ { "id": 2, "op": "resolve", "fonts": [ { "ps": "Helvetica-Bold", "family": "Helvetica", "style": "Bold" } ] }
← { "id": 2, "ok": true, "results": [ { "ps": "Helvetica-Bold", "status": "found", "name": "Helvetica Bold", "type1": false } ] }
→ { "id": 3, "op": "activate", "document": "poster.indd", "fonts": [ … ] }
← { "id": 3, "ok": true, "activated": 2, "results": [ … ] }
```

Statuses: `found`, `available`, `activated`, `turnedOffInWindows`, `fileMissing`, `notFound`.

### Plug-ins to build (step B)

Adobe UXP plug-ins (manifest v5) using only Adobe's public APIs:

- **Photoshop** (min 25): on document open (and on demand from a small panel), compare the fonts text layers use
  (`textKey.textStyleRange[].textStyle.fontPostScriptName`, via `batchPlay` `get` on each text layer) with the installed
  list (`batchPlay` `get` of the application `fontList`, `fontPostScriptName[]`); send the missing ones to `activate`;
  wait until they appear in `fontList`, then play `updateLayouts` inside `core.executeAsModal`.
- **InDesign** (min 18.5): on `afterOpen` (debounced) and on demand, take `doc.fonts` whose `status` is not
  `INSTALLED` (`NOT_AVAILABLE`, `SUBSTITUTED`), send them to `activate`, then call `app.updateFonts()` and re-check.
- Manifest network permission for the bridge: list both `ws://127.0.0.1:48620` and `ws://localhost:48620` and test
  each host. The plug-in reads the key from `bridge.json` (`localFileSystem` permission) or WBFonts writes it into
  the package it builds.
- Install for one user without the Adobe marketplace: WBFonts zips the plug-in to a `.ccx` and runs Creative Cloud's
  `UnifiedPluginInstallerAgent.exe /install <file>` as the signed-in (not elevated) user; or double-click the `.ccx`;
  or load it with the UXP Developer Tool while developing.
- Illustrator: no UXP for third parties; left out at first (its documents still work through part 1).

Known limits: a plug-in acts after the document opens, so the host may show its Missing Fonts dialog first (part 1
avoids that); InDesign can be slow to notice new fonts even after `updateFonts()`; variable-font instances and Type 1
fonts are reported as found but may not be usable in current Adobe apps.
