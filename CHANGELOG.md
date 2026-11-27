# Changelog

## 2026.11.27.2 — 2026-11-27

The first release.

### Fonts and libraries

- Libraries and nested sets, with drag and drop of files and folders. Fonts are copied into the WBFonts vault or left in place, your choice in Settings.
- Reads TrueType, OpenType, collections and PostScript Type 1. A font already in a library is recognised by its content and not added twice, even under another file name.
- Search by name, foundry, classification or tag, and save a search as a smart set. Built-in smart sets for active fonts, favourites, recently added, duplicates and problem fonts.
- Favourites, tags, notes and classifications per font.
- A check for fonts whose files have gone missing.

### Activation

- Activate until sign-out, or keep active so fonts come back each time WBFonts starts.
- A font is refused when one with the same PostScript name is already active. You can replace a font WBFonts activated; fonts installed in Windows or active through Adobe are never overridden.
- WBFonts stays in the notification area and can start when you sign in.

### Previews and browsing

- Live previews drawn straight from the font file, without activating it, including Type 1 fonts and Adobe's synced fonts.
- Find similar fonts: ranks every font by how much its letterforms look like the selected one. The first search studies each font once; later searches are instant.
- Glyph browser: every character a font has, by Unicode block, with buttons to copy the character or its code point.

### Font services

- Google Fonts: browse the whole catalogue, download any family, and use it like any other font. Only the family name is sent to Google.
- Adobe Fonts: fonts synced by Creative Cloud appear automatically, read-only, split into those active for every Windows app and those available only inside Adobe apps.
- Windows fonts: listed read-only, and can be turned off and back on without moving any file. Fonts Windows relies on are refused, and one command turns everything back on.

### Moving and sharing

- Import from Monotype Connect, Extensis Connect Fonts and Suitcase Fusion: libraries, sets, favourites and classifications. The Monotype vault is only read.
- Relink: point a library at your own copies of its fonts. WBFonts searches a folder and its subfolders, matches fonts by content, and keeps every font's sets, favourites, tags and notes.
- Collect for output: copies fonts into a folder or zip with a report. Adobe fonts are listed but not copied.
- Vault archives: one file with the catalogue and the vault's fonts. Restoring moves the current catalogue and vault into a Backup folder rather than deleting them.

### Appearance and install

- The Warm Butter glass look shared with FrameGrabber and VideoTrimmer: System, Light and Dark themes with seven accents, and the title bar merged with the menu bar.
- App icon in the same style as the other Warm Butter apps: a butter card with an "A" on a dark tile.
- Setup installs to `C:\Program Files\WarmButter\WBFonts` and needs no .NET runtime. The `wbfonts-cli` command-line tool is optional.

### Known limits

- Document auto-activation plug-ins for Adobe apps, and activating a set when a particular application starts, are not built.
- Turning off a font installed for all users, and restoring an archive from inside the app, were tested through the engine but not end to end on a real machine before this release.
- The Light theme and the non-default accents use FrameGrabber's values unchanged and were not checked visually in WBFonts.
