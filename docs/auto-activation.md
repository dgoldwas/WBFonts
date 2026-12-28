# Finding and activating a document's fonts

WBFonts can make the fonts an Adobe document needs active before (or while) the document is open. There are two parts.

## 1. Activate fonts for document (built)

File › Activate fonts for document… (or drop the file on the window) reads the font names a document stores, finds
them in the catalog and activates the ones in your libraries (Permanent), then offers to open the document. The app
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

Fonts in no library are then looked for in the font folder (`WBFonts.Core.Library.FontFolderLookup`; Preferences › Fonts,
on unless turned off, setting `activation.searchFontFolder`). Only files no library holds are read, outside the
Deleted and `.wbfonts` folders; each is read once and again when its size or time changes, and the folder listing is
reused for 30 seconds. They are matched as above (PostScript name, then family + style), and only the files of the
fonts asked for are added: to the default library, where they are, and to a set `Auto Added yyyy-MM-dd HH:mm` (one
from the same minute is reused) for sorting by hand later. Then they are activated with the rest. This applies to the
dialog, a dropped document, the plug-ins' `activate` and `wbfonts-cli document-fonts --activate`; `resolve` and
`document-fonts` without `--activate` change nothing.

## 2. The local connection and the Adobe plug-ins (built)

`WBFonts.Core.Bridge.FontBridge`: a WebSocket on 127.0.0.1 and [::1] (port 48620, or the next free one) while WBFonts runs. The
port and a random key are in `bridge.json` in the data folder (`%LOCALAPPDATA%\WBFonts` unless `WBFONTS_DATA` is set).
A client's first message must be `hello` with the key; upgrades with an `http(s)` Origin (web pages) are refused.

```json
→ { "id": 1, "op": "hello", "token": "…", "client": "photoshop" }
← { "id": 1, "ok": true, "app": "WBFonts", "version": "…", "protocol": 1 }
→ { "id": 2, "op": "resolve", "fonts": [ { "ps": "Helvetica-Bold", "family": "Helvetica", "style": "Bold" } ] }
← { "id": 2, "ok": true, "results": [ { "ps": "Helvetica-Bold", "status": "found", "name": "Helvetica Bold", "type1": false } ] }
→ { "id": 3, "op": "activate", "document": "poster.indd", "fonts": [ … ] }
← { "id": 3, "ok": true, "activated": 2, "addedToSet": "Auto Added 2026-11-29 14:05", "results": [ … ] }
```

Statuses: `found`, `available`, `activated`, `turnedOffInWindows`, `fileMissing`, `notFound`. `addedToSet` appears only when fonts were added from the font folder.

### The plug-ins

Adobe UXP plug-ins (manifest v5) in `adobe/`, using only Adobe's public APIs and the protocol above. Each package is
`adobe/shared/` (connection, panel, icons) plus the host's own `manifest.json` and `main.js`. They are embedded in
`WBFonts.Core` and packed by `WBFonts.Core.Bridge.AdobePlugins`.

- **Photoshop** (`com.warmbutter.wbfonts.photoshop`, 25 or later): `loadEvent: "startup"` in the manifest makes
  Photoshop load it at launch (otherwise UXP plug-ins load only when their panel or command is first used). Each
  document is checked once, the first time it is active: on the `open` notification, and by looking at the active
  document every 1.5 s, because opens made by scripts send no notification. It reads `textKey.textStyleRange[].textStyle`
  (`fontPostScriptName`, `fontName`, `fontStyleName`) of every text layer with one `batchPlay` `get` and sends all of
  them to `activate`. If any were activated, it waits (up to 20 s) until they appear in the application's
  `fontList.fontPostScriptName`, then plays `updateLayouts` (Type › Update All Text Layers) inside
  `core.executeAsModal`. A font WBFonts doesn't have but `fontList` names counts as fine (it comes with Photoshop).
- **InDesign** (`com.warmbutter.wbfonts.indesign`, 18.5 or later): InDesign loads it at launch. On `afterOpen`
  (debounced 0.8 s, since it fires for the document and its window) it sends all of `doc.fonts` to `activate`, using
  `postscriptName` or, when that is empty, the family and style from `name`. If any were activated, it calls
  `app.updateFonts()`, re-checks the fonts whose `status` is `NOT_AVAILABLE` or `SUBSTITUTED` every second for up to
  20 s, then calls `doc.recompose()`.
- **Why all fonts, not only the missing ones:** Photoshop keeps listing a font that was turned off while it ran, then
  fails to draw it ("Selected font failed during last operation") and shows it blank in the font menu. Only WBFonts
  knows whether the font is really active, so it is asked about every font; it activates the inactive ones and
  answers `available` for the rest.
- **Both:** a panel (Plugins › WBFonts for Photoshop / InDesign) with "Activate document fonts", a switch for
  checking on open (kept in the plug-in's `localStorage`), and the active document's fonts, problems first. While
  the panel is visible (UXP `show`/`hide`), it calls the host's `peek()` every 3 s: a `resolve` (which changes
  nothing) for the document's fonts, read again from the document when the active document changes (Photoshop keeps
  the text-layer fonts for 30 s otherwise; ↻ Check again reads them now). So closing the document clears the list,
  and fonts turned off in WBFonts show as "Not active". What the panel just did ("Activated 2 font(s).") is a
  separate message with a ✕: it goes after 15 s, or as soon as the fonts' state changes, so it never contradicts the
  list. It can be resized (the manifest needs a `maximumSize`). Icons follow Adobe's naming: the manifest names
  `icons/panel-dark.png` with `scale: [1, 2]` and the host loads `panel-dark@1x.png` / `panel-dark@2x.png`; a missing
  file shows as a blank square. Panel icons are line drawings on transparent, light for dark themes and dark for light
  ones. The command of the same name is in the Plugins menu. Events go to `adobe-plugins.log` in the data folder.
- **Same font, different name:** WBFonts may match a document's font by its name ignoring spacing and case
  (`BadhouseBold` to `Badhouse-Bold`) or by family and style. The bridge reports the face it chose (`matchPs`,
  `matchFamily`, `matchStyle`, `how`), but Adobe apps look fonts up by exact name, so activating it doesn't fix the
  document. The plug-in shows "Activated as …" and offers **Use the activated font(s)**, which changes the document:
  Photoshop sets `textItem.characterStyle.font` on text layers that use only that font (layers that mix fonts are
  counted and left for Type › Manage Missing Fonts); InDesign changes the applied font of paragraph and character
  styles, then runs find/change on `appliedFont` across the text. It is never done on open, only when asked.
- **Telling the person:** when a plug-in has WBFonts activate fonts, WBFonts shows a Windows notification naming the
  fonts and the document, and says so in its status bar.
- **Finding WBFonts:** the package's `wbfonts.json` holds the data folder WBFonts had when it built it; else
  `%WBFONTS_DATA%`, else `%LOCALAPPDATA%\WBFonts`. The plug-in reads `bridge.json` there (`localFileSystem:
  fullAccess`) and connects to `ws://localhost:<port>`, then `ws://127.0.0.1:<port>`. The manifest lists both hosts
  for ports 48620–48629.
- **Installing:** File › Install Adobe plug-ins… or `wbfonts-cli adobe-plugins [--install]` writes
  `WBFonts-<App>-<version>.ccx` to `<data folder>\Adobe plug-ins` and runs Creative Cloud's
  `UnifiedPluginInstallerAgent.exe /install <file>` as the signed-in user. Creative Cloud reports success for a version
  it already has but keeps the old files, so an installed copy is first removed with `/remove <name>`; removal goes by
  plug-in name, which is why the two plug-ins have different names. A `.ccx` can also be double-clicked, or the
  `adobe/<app>` folder (with the `shared` files copied in) loaded with the UXP Developer Tool.
- **Offered after install or update:** the first time the main window is shown, WBFonts looks for Photoshop 25+ and
  InDesign 18+ in `Program Files\Adobe` and compares the installed plug-in version (from
  `%APPDATA%\Adobe\UXP\PluginsInfo\v1\PS.json` / `ID.json`) with its own. If one is missing or older, it offers to
  install it. The answer is remembered per plug-in version in `adobe-plugins-offered.txt` in the data folder, so raising
  a manifest `version` makes the next update offer again. Setup runs silently during an in-app update, so the offer
  lives in the app, not the installer; the updater reopens WBFonts as the user, which Creative Cloud's installer needs.
- Illustrator: no UXP for third parties; its documents still work through part 1.

Tested on Photoshop 2027 (28.0) and InDesign 2027 (22.0) with a font in a WBFonts library that was not active: in
both, opening a document that used it activated it, and the app then listed it as installed.

**Another copy of the same font** (found on 2026-11-28, Photoshop 2027): Badhouse Bold, a WBFonts conversion from
Type 1, didn't draw in Photoshop ("program error", "Selected font failed", blank previews). The cause was Monotype
Connect's native Photoshop plug-in (`Plug-ins\Automate\ConnectFontManagementPS2027.8li`): it starts FMCore.exe, which
loaded old Type 1 copies of Badhouse from the Suitcase vault into the Windows session. The Type 1 Bold has the same
PostScript name, so Photoshop resolved Bold to that file, which current Photoshop can't draw. With that plug-in gone,
both OpenType files draw fine when activated while Photoshop runs, with no restart. Photoshop picks up OpenType PS
fonts activated while it runs just like TrueType ones; an earlier note here said it read them only at start-up, but
that came from tests on a PC with the same Monotype plug-in installed, and was wrong.

So the bridge now looks for such clashes. `WBFonts.Core.Activation.SessionFonts` lists the session's fonts of a
face's families with `EnumFontFamiliesEx`, and reports a conflict (`conflict: { text, type1, loader }` on a
`resolve` or `activate` result) when a font that isn't WBFonts' file looks like the same font:
- a Type 1 font (recognized by `NTM_TYPE1`; `GetFontData` returns nothing for those) with the same weight and slant,
  or whose family name ends with the style (old Type 1 fonts often put "Bold" in the family name at weight 400);
- any other font with the same PostScript name (read from its `name` table) whose `head` table differs from ours.

If FMCore.exe (Monotype or Extensis Connect) or another font manager is running, the message names it as the likely
loader. The plug-ins show "Another copy loaded" for the font, and the full sentence in the summary and the log. The
WBFonts window checks the same after you activate fonts (`ActivationService.FilesSwitched`; a plug-in's own switches,
marked with `ActivationService.ForPlugin`, are left to its panel) and shows a dialog the first time for each font.
The Photoshop plug-in still says "Restart Photoshop to use it" for an OpenType PS font that is active but missing
from Photoshop's font list after waiting about 20 seconds, which shouldn't normally happen.

Known limits: a plug-in acts after the document opens, so the host may show its Missing Fonts dialog first (part 1
avoids that); variable-font instances and Type 1 fonts are reported as found but may not be usable in current Adobe
apps; a Photoshop smart object's own fonts are not read. When the plug-in's files change, raise `version` in both
manifests so Creative Cloud treats it as an update.
