# Frequently asked questions

Answers to the questions people ask most about WBFonts. The full guide is in the [README](../README.md); inside WBFonts, press **F1** or choose **Help › WBFonts Help** for both.

## Setting up

### What does WBFonts do?

It keeps the fonts you own in libraries and sets, shows them with live previews, and switches them on in Windows only when you ask. Google Fonts and the fonts Adobe Creative Cloud has synced appear beside your own, so you can browse and compare everything in one place.

### Which versions of Windows does it run on?

Windows 10 or 11, 64-bit, with the Microsoft .NET 8 Desktop Runtime. Setup installs the runtime from Microsoft when it's missing, so there's nothing to do yourself unless the computer is offline; then install it from [dotnet.microsoft.com](https://dotnet.microsoft.com/download/dotnet/8.0) (".NET Desktop Runtime", Windows x64) and run Setup again. There is no Mac version.

### Which font formats can it read?

TrueType (`.ttf`), OpenType (`.otf`), collections (`.ttc`, `.otc`) and PostScript Type 1 (`.pfb` with its `.pfm`). Web fonts (`.woff`, `.woff2`) and Mac suitcases aren't read. **Library › Clean up PostScript fonts…** turns Type 1 fonts into OpenType, which is worth doing: newer Adobe apps no longer load Type 1.

### How do I add my fonts?

Drop font files or folders anywhere on the window, or use **File › Add fonts…** or **Add a folder of fonts…**. To look through a big font archive and pick only some, use **Tools › Search folder for fonts…**. It remembers what it read in a hidden `.wbfonts` folder inside the folder searched, so searching the same folder again reads only new and changed files.

### Does WBFonts copy my fonts, or use them where they are?

By default each font is copied into the font folder, so it keeps working if the original is moved or deleted. Turn that off in **Edit › Preferences** to have WBFonts point at fonts where they already are. Either way, a font already in the library isn't added twice, even under another file name.

### I'm moving from Monotype Connect, Extensis Connect Fonts or Suitcase Fusion. What comes across?

**File › Import from Monotype Connect…** brings across personal libraries, sets, favorites and classifications from any of the three. Choose whether to copy the fonts or reference them in the old vault. Afterwards, **Library › Relink fonts to a folder…** can point the library at your own copies of the fonts instead. The old app's vault is only read, never changed.

Quit the old font manager once you've switched. Two font managers activating fonts at once can leave an app using the other one's copy of a font.

## Activating fonts

### Does looking at a font activate it?

No. Previews, the glyph browser, family pages and Find similar fonts all draw straight from the file. A font is switched on in Windows only when you activate it.

### What's the difference between Temporary and Permanent?

**Temporary** (Ctrl+O) lasts until you sign out or restart. **Permanent** (Ctrl+Shift+O) comes back every time WBFonts starts. Click the dot at the start of a row to switch between them.

### My permanent fonts didn't come back after a restart.

Windows forgets every activated font when you sign out; WBFonts switches the permanent ones back on when it starts. Turn on **Start WBFonts when I sign in** in **Edit › Preferences** so that happens without opening it yourself.

### A font won't activate because it "conflicts". Why?

Two fonts with the same PostScript name can't be active together, because apps can't tell them apart. If the active one was activated by WBFonts, you're offered to replace it. A font installed in Windows, or active through Adobe Fonts, is never overridden; turn the Windows one off first (**Library › Turn selected Windows fonts off…**) if you need your version.

### I activated a font, but my app doesn't show it.

Most apps notice new fonts straight away, but some only read the font list when they start. Restart the app. If it still doesn't appear, check the font is active (its dot is filled) and that **Problem fonts** in the sidebar doesn't list it.

### Can WBFonts activate the fonts a document needs?

Yes. **File › Activate fonts for document…**, or drop the file on the window, reads the fonts an InDesign, Illustrator, Photoshop, PDF or EPS file uses and activates the ones you have. For Photoshop and InDesign, **File › Install Adobe plug-ins…** does it automatically each time a document opens.

### How do I switch everything off?

**Edit › Deactivate all fonts**. Closing the library database also switches its fonts off.

## Google Fonts and Adobe Fonts

### I deactivated a Google font and it disappeared.

That's on purpose: deactivating a Google font deletes its downloaded file, so unused downloads don't pile up. Download it again from **Google Fonts › Browse all families** whenever you need it. **Edit › Deactivate all fonts** only switches Google fonts off.

### Why can't I activate, deactivate or export Adobe Fonts?

Adobe's license keeps those fonts inside Creative Cloud, so only Creative Cloud can switch them on and off. WBFonts shows them, read-only, and updates by itself when you change them in Creative Cloud. **Deactivate in Adobe Fonts…** opens the family's page on fonts.adobe.com, where you can switch it off.

### Can I turn off fonts that came with Windows?

Some. Right-click fonts under **Windows Fonts** and choose **Turn off in Windows…**. The file isn't moved or deleted, and **Library › Turn all Windows fonts back on** undoes everything. Fonts Windows relies on, such as Segoe UI, Arial and Calibri, can't be turned off. Fonts installed for all users need an administrator.

## Your files and your data

### Where are my fonts and my library kept?

The library database is `%LOCALAPPDATA%\WBFonts\wbfonts.db`, and fonts copied into WBFonts go in the font folder, which you can move in **Edit › Preferences › Font folder**. **Help › Open data folder** and **Library › Open font folder** open them in Explorer. The README's [Where things live](../README.md#where-things-live) lists everything.

### I deleted or removed a font by mistake.

**Edit › Undo** (Ctrl+Z) takes back the last 50 changes, including removing fonts and deleting their files, until WBFonts closes. After that, deleted files are still in the font folder's **Deleted** folder (**Library › Open Deleted folder**): add them back from there.

**Remove from WBFonts** (Delete) never touches any file. **Delete font files…** (Shift+Delete) moves them to the Deleted folder.

### What happens to my fonts if I uninstall WBFonts?

Uninstalling removes the program and its start-at-sign-in entry. Your library database, font folder and fonts are left where they are, so reinstalling picks up where you left off. Fonts WBFonts activated stay on until you sign out.

### How do I back up, or move to a new computer?

**File › Create vault archive…** writes one file holding your libraries, sets, tags, favorites, notes and the fonts themselves. On the new computer, install WBFonts and choose **File › Restore from archive…**. What was there before is kept in a backup folder, not deleted.

### Can I use the same library on more than two computers?

Yes. On each computer, use a local copy of the font folder. A sync program (FreeFileSync, a NAS client, Dropbox) can mirror that folder across all your computers. Tick **Share this library with my other computers** in **Edit › Preferences › Font folder**. Libraries, sets, tags, favorites and notes then stay in step; what's active stays each computer's own. See [Several computers, one library](../README.md#several-computers-one-library).

### Does WBFonts change my font files?

Only when you ask it to, with **Correct details…** or **Move to family**, which write the new names into the file. The original is kept in the Deleted folder, and **Put back the original font…** restores it byte for byte. Nothing else writes to a font file.

### Does WBFonts send anything over the internet?

Only for these:

- **Google Fonts.** Browsing fetches the catalog; downloading a family sends Google its name; a preview sends the family name and the letters of your preview sentence.
- **Updates.** WBFonts asks GitHub for the latest release shortly after it starts and every six hours.
- **Adobe Fonts.** **Deactivate in Adobe Fonts…** opens fonts.adobe.com in your browser.
- **Help.** Help menu links open GitHub in your browser.

Your fonts, libraries and settings never leave your computer, except through a sync program you set up yourself.

## Troubleshooting

### Some fonts show under Problem fonts.

Their files are missing: moved, deleted, or on a drive that isn't connected. Run **Tools › Verify database…**: it finds files that moved within the font folder and fixes them, and lists the rest. If the files were on a drive that wasn't connected, connect it and verify again.

### Most of the menus are grayed out.

No library database is open. Open one from the list in the window, or make one with **File › New library database…**. Commands that work without one, such as **Restore from archive…** and everything in the Help menu, can be used at any time.

### Search doesn't find a font I know I have.

A search looks only in the sidebar row you're on, and in the field chosen at the left of the search box. Choose **All fonts** and **All fields**, and check that none of the source buttons above the list is off.

### A font looks wrong, or an app won't use it.

Run **Tools › Verify font folder…**. It opens every font, checks for damage inside, and checks that Windows will load it. If a font's family or style name is the problem (a family split in two, an italic not marked italic), **Correct details…** fixes it in the file.

### WBFonts says an update is available. Is it safe to install?

Updates come from this repository's [releases](https://github.com/dgoldwas/WBFonts/releases). WBFonts checks that the installer arrived exactly as published before it runs, and Windows asks for permission to install. Fonts you've activated stay active.

### Closing the window didn't quit WBFonts.

It keeps running in the notification area so permanent fonts and the Adobe plug-ins keep working. Use **File › Exit WBFonts**, or right-click the tray icon, to quit.

### How do I report a bug or ask for a feature?

Choose **Help › Report a problem…**, which opens a new [GitHub issue](https://github.com/dgoldwas/WBFonts/issues) with your WBFonts and Windows versions filled in. Say what you did, what you expected and what happened instead. A **Save report…** from Verify, or the `wbfonts-cli` output, helps.
