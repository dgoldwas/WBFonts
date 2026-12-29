# Changelog

## 2026.12.29.3 — 2026-12-29

### Fixed

- **WBFonts no longer opens the wrong library database when the file that says which one was open is in use.** If another program, such as a backup or a virus scanner, holds that file for more than about two seconds as WBFonts starts, WBFonts now says so and shows its start window instead of opening the default library database. Nothing is changed: start WBFonts again a moment later and your own database opens, or open it yourself from the start window. An archive waiting to be restored keeps waiting for the next start.
- **The command-line tool stops with the same message** instead of working on the default library database. Naming a database with `--catalog` or `--data` still works.
- **A window you haven't moved no longer loses its saved place.** If the file that remembers window places was in use when a window opened, the window came up in its default place, and closing it saved that place over the good one. Now only a place you moved or resized it to is saved.

## 2026.12.29.2 — 2026-12-29

### Fixed

- **WBFonts no longer forgets where its windows were** when another program, such as a backup or a virus scanner, briefly holds the file that remembers them. It tries again for a moment, and never replaces a file it couldn't read.
- **It no longer forgets which library database was open, or the recent ones,** for the same reason. Before, if that file was held just as WBFonts started, it could open the default library database instead of yours and clear the list under **File › Open recent**. Your libraries and fonts were not affected.

## 2026.12.29.1 — 2026-12-29

### Added

- **The start window has the full top bar and menus**, like the main window. While no library database is open, commands that need one are grayed out; the rest work, including everything in the Help menu, **F1**, **Install Adobe plug-ins…**, **Restore from archive…** and **Turn all Windows fonts back on**. **Update available** shows there too.
- **Help covers more of WBFonts**: a new first page, the main window, searching and smart sets, favorites, tags and notes, a family's page, and more under **Troubleshooting**. **What's new** is among the links at the bottom left of the Help window.

### Changed

- **Help uses the names on the buttons**, Temporary and Permanent, instead of older ones, and says correctly what deleting a library or a set does.

### Fixed

- The Help window showed every group heading once more each time it was opened.
- If WBFonts couldn't restore an archive and no library database was open, it didn't say so.

### Checked before release

A test copy of the program was started with no library database open: the start window came up with its menus, and an archive that couldn't be restored was reported. The Help menu, the Help window and the start window were gone through in tests, in light and dark.

## 2026.12.28.3 — 2026-12-28

### Added

- **You can cancel a download of an update.** Choose **Help › Check for Updates…** while it downloads to see how far it is, with **Cancel download**. A check that takes more than half a second can be canceled too.

### Changed

- **Everything about updates is in one window**, the same as in the other Warm Butter apps: whether you're up to date, a new version, the download, a problem, and the question before installing. Before, some of it came as a notification in the corner and some in different-looking dialogs. The checks WBFonts makes by itself are as quiet as before.
- **Pressing Enter or the space bar can't install an update by accident.** When a downloaded update is ready, the window starts on **Later**. While WBFonts is still working on something, such as adding fonts, the window says so and **Install now** waits until it's done.

### Checked before release

The finished program was started with an empty library: it opened, showed this version, opened Preferences, and reopened its main window in the same place. The update window was gone through with made-up updates, without installing anything.

## 2026.12.28.2 — 2026-12-28

### Added

- **A gear for Preferences** at the top right, beside the window buttons. **Edit › Preferences…** and **Ctrl+,** still open it too.

### Changed

- **The top of the main window has two rows**, like WB Tunes and Spreadshot. The first has the WBFonts name, the library database that's open, your font counts, **Update available** when there is one, and the gear. The menus are on the second. The window's smallest size is the same, so at that size the font list shows about one font fewer.
- **You can drag the window by the library database's name and the font counts**, as by the rest of the first row. Rest the pointer on the name to see where its file is.
- **The menus are easier to use from the keyboard**: a ring shows which menu you are on.

### Fixed

- **Uninstalling leaves no empty WarmButter folder** in the Start menu. The folder stays if other Warm Butter apps use it.

### Checked before release

The finished program was started with an empty library: it opened, showed this version, opened Preferences from the gear, and reopened its main window in the same place.

## 2026.12.28.1 — 2026-12-28

### Added

- **Windows open where you left them.** The main window, Preferences, Help, Search folder for fonts, the glyph and verify windows and the start window each remember their place, size and whether they were maximized, on the same monitor. If that monitor is gone, the window moves onto one you have.

### Changed

- **Settings is now Preferences**, opened with **Edit › Preferences…** or **Ctrl+,**. Its pages are down the left side, and **OK** saves your changes while **Cancel** puts everything back, including the theme and accent you were trying out. Moving the font folder, **Sync now** and **Clear previews** still happen as soon as you choose them.
- **Buttons, fields, dropdowns, check boxes, dialogs and tooltips match WB Tunes** and the other Warm Butter apps. Buttons that delete something are red.
- **The selected sidebar row has a bar at its left edge**, as in WB Tunes, and the white square where the font list's two scroll bars meet is gone.
- **News appears in a small note at the bottom right** instead of the status bar, and goes away by itself. When something couldn't be done for some fonts, the note lists them and stays until you close it. The status bar still shows work in progress and how things stand.

## 2026.12.21.1 — 2026-12-21

### Added

- **Compare fonts across libraries.** Select up to eight styles and choose **Pin for comparison** in the details panel or right-click menu. Change the preview text or size to compare them together.
- **Return to recent fonts and searches.** The history button beside search keeps your last eight individual font selections and searches. History and pins clear when you switch databases or quit.

### Changed

- **Faster startup and scrolling.** WBFonts skips a second list load when Windows and Adobe fonts are unchanged, does less work when restoring active fonts, and opens uncached previews in the background.
- **Faster search and preview editing.** Searches within smart sets and Google Fonts use fewer database operations. Typing a sample no longer rebuilds the details panel on every keystroke.
- **Activation and downloads are in the toolbar.** The details panel now has room for comparison controls. Empty search results explain when filters hide matches and offer a shortcut to matching Google Fonts families when available.

### Fixed

- **Closing WBFonts during a shared-library sync can't make it crash.** If a sync happened to reach the check for removals made on another computer just as the window closed, WBFonts could quit with an error. It now holds those removals until the next sync.

## 2026.12.19.1 — 2026-12-19

### Changed

- **The Start menu shortcut is in a WarmButter folder.** Setup now puts WBFonts under **WarmButter** in the Start menu, beside other Warm Butter apps, and removes the shortcut earlier versions put at the top level. Uninstalling removes the folder only when nothing else is left in it.

### Fixed

- **WBFonts no longer seems frozen, and Adobe apps no longer miss fonts, while a shared-library question waits.** When another computer removed a lot of fonts from a shared library, WBFonts stopped syncing until you answered whether to remove them here too. If WBFonts was in the notification area, that question opened behind other windows, so WBFonts looked frozen. And because syncing had stopped, fonts added on your other computers never arrived, so InDesign and Photoshop couldn't find them. Now syncing carries on and only the removals wait. If the window is hidden or minimized, a notification says so, and WBFonts asks when you next open it. Choosing **Remove them here** removes them straight away. If more fonts were removed in the meantime, WBFonts asks about those separately.

## 2026.12.08.1 — 2026-12-08

### Changed

- **Searching a folder for fonts again is fast.** **Tools › Search folder for fonts** now remembers what it read from each font file, so the next search of the same folder reads only the files that are new or changed since and takes seconds instead of minutes: a folder of 21,000 fonts went from about 4 minutes to under 2 seconds. A folder searched before is searched straight away when the window opens. The cache is kept in the searched folder itself, in a hidden `.wbfonts` folder, so it works with any library database and on another computer that keeps the same folder in step. When the folder can't be written to, it's kept in WBFonts' data folder instead.

## 2026.12.02.1 — 2026-12-02

### Changed

- **Much smaller download and install.** WBFonts and `wbfonts-cli` now run on the Microsoft .NET 8 Desktop Runtime that other Warm Butter apps share, instead of each carrying their own copy of .NET. Setup is about 3 MB instead of 98 MB, and `WBFonts.exe` is about 4 MB instead of 73 MB.
- **Setup installs the .NET 8 Desktop Runtime when it's missing.** It downloads it from Microsoft and installs it before WBFonts, silent updates included. If that can't be done (no internet, for example), Setup stops and says where to get the runtime instead of installing a WBFonts that can't start.

## 2026.12.01.5 — 2026-12-01

### Fixed

- **Verify database checks only your libraries.** It was also reading every font file in the font folder to look for ones no library holds, so with a big font folder it read tens of thousands of files instead of the fonts in your libraries. That check now belongs to **Verify font folder**, which reads every file there anyway. Verify database still finds a missing font that moved elsewhere in the font folder, reading only files of the same size.

## 2026.12.01.4 — 2026-12-01

### Fixed

- **Smooth previews for Adobe Fonts and PostScript Type 1 fonts.** Their samples were drawn with hard, stair-stepped edges, because Windows often switches smoothing off for these fonts at list sizes. They're now drawn larger and scaled down, so edges are properly smoothed and letter spacing is truer, with stroke weight matched to the rest of the list in light and dark themes. They're drawn in the background too, so the list stays quick, and a row keeps its sample on screen while you type new preview text or change the size.

## 2026.12.01.3 — 2026-12-01

### Changed

- **Font lists are much snappier.** Previews no longer hold up the window while their fonts are opened. A font from a folder WBFonts hasn't read yet is opened in the background and its sample appears a moment later, so scrolling, switching lists and searching stay responsive; on a library of fonts kept in place, showing the first screenful went from about five seconds to a tenth of a second. Each font is also opened about 30 times faster than before, which speeds up the family page, the details panel, the folder search and **Find similar fonts**' first study of your fonts.
- A font that turns out to be damaged while its sample is drawn now shows "Preview not available" instead of an error message.

## 2026.12.01.2 — 2026-12-01

### Added

- **Specimens view.** A third choice beside **Fonts** and **Families** shows your preview text in every font, large and across the whole list, wrapping onto a second line instead of being cut off. A small caption above each sample gives the name, classification and foundry. Point at a font, or select it, and **Temporary**, **Permanent** and **Deactivate** appear on its row, filled in for the state it's in, so you can try a font and switch it on in one click; **Family** opens its family page. The view has its own preview size (16 to 144 px), folds the details panel away until you bring it back with **Ctrl+I**, and works for lists of similar fonts too.

### Changed

- The README's first screenshot shows the Specimens view.

## 2026.12.01.1 — 2026-12-01

### Added

- **Help inside WBFonts.** **Help › WBFonts Help** (**F1**) opens the guide and a new list of frequently asked questions, by topic, with a search box that finds and marks every mention. It's built into WBFonts, so it works without the internet, and says the same as the GitHub page. **Help › Frequently asked questions** and **Keyboard shortcuts** open it at those topics.
- **Report a problem.** **Help › Report a problem…** opens a new GitHub issue with your WBFonts and Windows versions filled in. **What's new** and **WBFonts on GitHub** are in the Help menu too.
- **FAQ** ([docs/FAQ.md](docs/FAQ.md)) and a table of keyboard shortcuts in the README.
- **MIT License.** WBFonts is open source under the [MIT License](LICENSE); the license is installed beside the program as `LICENSE.txt`. About, the Help window and the Help menu link to [warmbutter.com](https://warmbutter.com).

### Changed

- **Checking for updates needs no GitHub sign-in.** WBFonts' releases are public now. A GitHub token or CLI sign-in is still used when there is one, and dropped if GitHub turns it down.

## 2026.11.29.5 — 2026-11-29

### Added

- **Missing fonts are looked for in the font folder.** When a document needs a font that's in no library, **Activate fonts for document** (and dropping a document on the window, the Photoshop and InDesign plug-ins, and `wbfonts-cli document-fonts --activate`) now looks for it among the font folder's files that no library holds. The files found are added to your default library where they are, and to a set named **Auto Added** with the date and time (for example "Auto Added 2026-11-29 14:05"), then activated with the rest, so you can sort them into your own sets later. Only the styles the document uses are added. Turn it off in **Settings › Fonts**.

## 2026.11.29.4 — 2026-11-29

### Fixed

- **WBFonts remembers how you left it.** Libraries, sets and headings you fold in the sidebar stay folded, and the ones you open stay open, when WBFonts restarts, and when the sidebar refreshes after a change or a sync from your other computer. Before, it opened the library or set holding whatever was selected every time. The sidebar row you were on and the families you opened in the list come back too.

## 2026.11.29.3 — 2026-11-29

### Added

- **Undo.** **Edit › Undo** (**Ctrl+Z**) takes back the last change to your library, and the ones before it, up to 50: removing fonts or deleting their files (the files move back from the Deleted folder), dragging fonts to a library or set, taking them out of a set, favorites, tags, notes, classifications, activating and deactivating, and making, renaming, moving or deleting libraries, sets and smart sets. Fonts come back with their sets, tags, favorites and notes, switched on as they were. The menu item says what it will undo.
- **Verify database and Verify font folder** (Tools menu). Verify database checks every font in your libraries against its file: missing, moved or changed files, PostScript fonts without their .pfm, lost originals of corrected fonts, and font files in the font folder that no library holds. Verify font folder reads every file there: that each font opens, isn't damaged inside, and that Windows will load it, plus duplicate copies and files that aren't fonts. Problems are listed worst first, with **Fix all** for the ones that can safely be fixed (relink a moved font, read a changed one again, add loose fonts to the library, move junk to the Deleted folder) and **Save report…**. Also `wbfonts-cli verify db|folder [--fix]`.

### Changed

- **Library › Check for missing font files** is now **Verify database…**, which does that and much more.
- **Delete removes, it doesn't delete.** **Remove from WBFonts** (the **Delete** key) no longer deletes the copies WBFonts keeps in the font folder: it only takes the fonts out of WBFonts, so it no longer asks first, and Ctrl+Z puts them back. Deleting files is still **Delete font files…** (**Shift+Delete**). Deleting a library or a set with its fonts leaves their files alone in the same way.

## 2026.11.29.2 — 2026-11-29

### Changed

- **Settings is split into tabs:** **Appearance** (theme and accent), **Font folder** (where fonts are kept, and sharing with your other computers) and **Fonts** (starting at sign-in, copying added fonts, Google Fonts previews). The window is much shorter and keeps the same height as you switch tabs.

## 2026.11.29.1 — 2026-11-29

### Added

- **Two computers, one library.** If a sync program (FreeFileSync, a NAS client, Dropbox) keeps the same font folder on your computers, tick **Share this library with my other computers** in Settings on each one. WBFonts then keeps the library the same on all of them: which fonts are in which library, sets, tags, favorites, notes, classifications, saved searches, corrections and removals. A second computer pointed at its copy of the folder is offered the library and takes it in without importing anything. WBFonts copies nothing between computers itself. See "Two computers, one library" in the README.
- **WBFonts follows the font folder.** In a shared library, a font file you move inside the font folder keeps its sets and tags, and font files that turn up there without being in a library are counted in the status bar and listed by **Library › Add new fonts from the font folder…**.
- **Active fonts in a shared font folder load from their own copies,** so the folder's files are never held open and your sync program can always update them. A font kept active stays active at sign-in even when the font folder's drive isn't connected.
- **Library › Sync shared library now**, and `wbfonts-cli share on|off|sync|status` and `wbfonts-cli font-folder [PATH]`.

### Changed

- **Google Fonts downloads are kept beside the library database,** not in the font folder, so a shared font folder never carries one computer's downloads to another. Existing downloads move the first time the database opens, staying active if they were.
- **The original of a corrected font is kept in a folder named for its content** rather than a number, so two computers correcting different fonts never pick the same folder. Originals kept by earlier versions stay where they are and still work.

### Safety

- A font file that goes missing is never treated as removing the font, on this computer or any other. An empty font folder where the library has fonts changes nothing.
- When another computer removed 20 or more fonts, or a library, WBFonts asks before doing the same here, and never does it while closing.

## 2026.11.28.18 — 2026-11-28

### Added

- **Find similar fonts keeps its results in the sidebar.** Each search gets a row under a new **Similar fonts** heading ("Like Minion Pro Semibold"), so you can look elsewhere and come back. Searching again from one of the results adds another row. Searches clear 30 minutes after they're made; the one you're looking at waits until you leave it. Right-click a row (or press Delete) to remove it, or right-click the heading to clear them all. Up to ten are kept, and none are kept when WBFonts closes.
- **Search within similar fonts.** Typing in the search box narrows the matches, and the font they're compared with stays first.

### Fixed

- **A new list starts at the top.** Finding fonts like a result you'd scrolled down to kept the list scrolled down; now any list that replaces another starts at the top.
- **The sidebar no longer jumps to All fonts** when it is rebuilt while it has the keyboard focus, such as after renaming a set.

## 2026.11.28.17 — 2026-11-28

### Added

- **Deactivate in Adobe Fonts.** Right-click an Adobe font and choose **Deactivate in Adobe Fonts…**, click its state dot, or press **Deactivate** (Ctrl+K). WBFonts opens the family's page on fonts.adobe.com, where you deactivate it. Only Adobe can switch its fonts off, through your account. Creative Cloud then removes the font from this PC, and WBFonts updates by itself. Each family opens once, and selecting more than four families opens your fonts list on fonts.adobe.com instead of a tab for each. Page addresses come from Creative Cloud's list of synced fonts, and only pages on fonts.adobe.com are opened.

## 2026.11.28.16 — 2026-11-28

### Changed

- **Duplicates says where each font's twin is.** A font is a duplicate when another font has the same PostScript name: in your libraries, in Windows, in Adobe Fonts or in Google Fonts. Each row now has a line under the name, such as "Also in Adobe Fonts" or "Also in Editorial, Windows Fonts". A family heading adds "also in …" after its styles. The tooltip lists every other copy with its version and file, and says that only one of them can be active at a time. The note names every copy, so a font whose twin is hidden by the Show filter (only Your libraries ticked, say) no longer looks like it has none.

## 2026.11.28.15 — 2026-11-28

### Changed

- **Deactivating a Google font deletes it.** Deactivate (Ctrl+K), Disabled on the state dot, and `wbfonts-cli deactivate` now delete the downloaded file of each Google font, not just switch it off. The font leaves the library and any sets it was in, and the file is deleted for good rather than moved to the Deleted folder, since it downloads again in one click from Browse all families. Deactivating one style leaves the rest of the family; when the last style goes, the family's folder and license go too. Deactivate works on a selected Google font even when it isn't active, and its tooltip says the files will be deleted. **Deactivate all** and closing a library database still only switch Google fonts off.

## 2026.11.28.14 — 2026-11-28

### Added

- **A font folder you choose.** **Edit › Settings › Font folder** shows where WBFonts keeps its fonts: the ones copied into it, in folders by family, and Google Fonts downloads. **Change…** picks another folder and moves everything there. Active fonts are switched off while their files move, then back on, and fonts you added without copying stay where they are. Each library database has its own. **Tools › Search folder for fonts…** now starts in the font folder, and **Library › Open font folder** opens it.
- **A Deleted folder inside the font folder** for everything WBFonts sets aside instead of deleting: **Deleted fonts**, **Retired PostScript fonts** (moved from the data folder) and **Originals of corrected fonts** (moved from the vault's hidden `.originals` folder). It's never read as part of the library, and folder searches skip it. **Library › Open Deleted folder** opens it. Its READ ME says what each folder is for.
- **Delete font files…** (right-click a font, or **Shift+Delete**) takes the selected fonts out of WBFonts and moves their files to `Deleted\Deleted fonts`, in a dated folder with a list of where each file was. A warning first says the fonts leave every library and set, and where their files go. It also says when a collection file takes fonts you didn't select with it, and when files from outside the font folder move too. Windows, Adobe and Google fonts are never deleted.

### Changed

- **A font already in the font folder is added where it is** instead of being copied beside itself, and removing it from WBFonts leaves the file alone.
- "Copy added fonts into the WBFonts vault" is now **Copy added fonts into the font folder**.

## 2026.11.28.13 — 2026-11-28

### Changed

- **Browse all families uses the same action bar as the other lists**: the selection count, then **Download**, **Download and activate** and **Remove** where the activation buttons usually sit, with the preview sentence and size slider on the right. The category list, Downloaded only and refresh stay on the filter line above it. Buttons that can't act on the selection are grayed out.

## 2026.11.28.12 — 2026-11-28

### Changed

- **Width in Correct details… lists the other names foundries use** beside the standard ones: Ultra Compressed, Compressed and Narrow on the condensed side, and Semi Extended, Extended (or Wide), Extra Extended and Ultra Extended on the expanded side. Compressed sits at Extra Condensed, since it's usually narrower than Condensed; Extended is the same as Expanded.

## 2026.11.28.11 — 2026-11-28

### Added

- **Previews of Google Fonts you haven't downloaded.** Browse all families has a **Preview** column showing your preview sentence in each family. Google sends a cut-down copy of the family with just the sentence's letters, a few kilobytes, so nothing is installed and WBFonts itself is no bigger. Samples are fetched only for the rows on screen once scrolling stops, never for rows scrolled past, and they're kept and reused, so a sentence with the same letters doesn't fetch again. A new sentence fetches samples for the visible rows once typing pauses. Until a sample arrives, or while offline, the row shows the sentence in the interface font. Layouts saved before this get the column once, after the family name.
- **Google families open to show their styles.** Click the arrow beside a family, or press Right (Left closes it), to list every style it has (Thin to Black, with the italics), each previewed in that style. A family's row is previewed in its regular style, or its first style when it has no regular, such as an italic-only family.
- **Details for Google families.** Selecting a family or one of its styles fills the details pane: a large "Aa Gg" and your sentence in that style, Download and Download and activate buttons, the category, designers, number of styles, variable axes ("wght 100–900"), languages, popularity, when Google added it, when it was last updated, and every style. WBFonts now keeps each family's styles, designers and axes from Google's catalog, which is fetched again once after updating.
- **Settings › Clear previews** shows how many samples are kept and how much room they take, and deletes them. Samples older than four months are deleted on their own.

### Fixed

- **Scroll bar thumbs stay big enough to grab.** In long lists, such as the 1,961 Google families, the thumb shrank to a few pixels. It is now at least 40 pixels, and dragging it still reaches both ends of the list. It is also a little easier to see.

## 2026.11.28.10 — 2026-11-28

### Added

- **Correct details…** fixes fonts that came with the wrong details: right-click, the Edit menu, F2, or the button on a family's Info tab. Change the family, style, weight, width, slope, foundry or classification of one font or many. A field where the fonts differ starts empty and is left alone unless you fill it in. The change is **written into the font file**: names (with the usual Windows naming for Regular, Italic, Bold and Bold Italic), weight and width classes, the italic and bold flags, and the classification fields. Checksums are recomputed, and an invalid signature is removed. The file then **moves to match**: a vault font goes to its new family's folder, and a font kept in place moves when its folder or file was named after the old name. Active fonts are turned off, changed and turned back on. Collections (.ttc) are corrected one face at a time. Before anything is written, a summary lists what will change, what can't (Windows, Adobe and Google fonts, PostScript Type 1, and the styles of variable fonts) and why.
- **Move to family** (right-click): merge the selected fonts into another family, split them into a **New family…**, or **Rename** a whole family. Fonts moving into a family their name starts with take the rest of their old name as their style ("Badhouse Light" into "Badhouse" becomes "Light").
- **Put back the original font…** WBFonts keeps the original of every file it corrects, in the vault's `.originals` folder, and restores it byte for byte with its original name and folder. Adding the original again counts as "already in WBFonts", and relinking never offers it in place of the corrected file.
- **Corrected fonts** smart set, and a pencil after the name of a corrected font. The family page's Info tab says whether a font was corrected.
- **The PostScript name is kept** unless you ask to change it, since documents refer to fonts by it. When it does change, WBFonts remembers the old names, so Activate fonts for document and the Photoshop and InDesign plug-ins still find the font.
- **`wbfonts-cli fix` and `unfix`** do the same from the command line.

### Changed

- **A classification you choose is kept** by the font's content, so it survives a Windows or Adobe font being read again, removing and adding the font, and correcting it.

## 2026.11.28.9 — 2026-11-28

### Added

- **Group by family in Search folder for fonts.** Tick **Group by family** to see one row per family in each folder, with a preview of its regular style, how many styles were found, the folder, its formats and how much of it WBFonts already has ("3 of 8 not in WBFonts"). A family found in two places, such as an OTF and a TTF copy, shows once for each folder. Click the arrow (or press Right and Left) to list its styles and files. Selecting a family and pressing **Add** adds all of its styles. The choice is remembered.

## 2026.11.28.8 — 2026-11-28

### Added

- **Tools › Search folder for fonts.** Choose a folder, such as your font archive, and WBFonts reads every font file in it and its subfolders without adding or activating anything. Each font shows a preview, its name, its path in the folder, its format and whether WBFonts already has it: "Not in WBFonts", "In *library*", or "Another version in *library*" when a font with the same PostScript name but a different file is cataloged. Fonts already in WBFonts are hidden unless you untick the box. Search by family, style, PostScript name, foundry or file path, select the fonts you want, choose a library and optionally a set, and press **Add**. Right-click for Show in Explorer and Copy file path. The last folder is remembered.

## 2026.11.28.7 — 2026-11-28

### Fixed

- **Fonts weren't studied for Find similar after adding them** when some files couldn't be read. The "Some files were not added" message came first, and the list refresh and the studying waited until it was closed. They now start straight away, while the message is open. The same goes for converting PostScript fonts, relinking and switching Windows fonts.
- **A font that made the drawing hang stopped all later fonts from being studied.** If studying makes no progress on one font for a minute, that font is set aside and the rest carry on. WBFonts also checks every minute for fonts still to study, and writes any font it couldn't draw to similarity.log in the data folder.

### Changed

- **The status bar shows the studying** on its right ("Studying fonts for Find similar: 120 of 250"), then "Find similar is ready" for a few seconds, without replacing the status on the left.

## 2026.11.28.6 — 2026-11-28

### Added

- **WBFonts spots another program's copy of the same font.** When a plug-in asks for a document's fonts, or you activate fonts in WBFonts, it checks the fonts Windows has loaded. Another file with the same names (or an old PostScript Type 1 copy of the same style) is reported, because apps may pick that file instead. The panel shows "Another copy loaded", the summary and log give the full reason, and WBFonts shows a dialog the first time for each font. If Monotype Connect or Extensis Connect (FMCore.exe) or another font manager is running, the message says it is probably the one. This was the cause of Badhouse Bold not drawing in Photoshop: Monotype Connect's Photoshop plug-in had loaded an old Type 1 copy with the same name.

### Changed

- **Fonts activated for a document are Permanent,** from a Photoshop or InDesign plug-in or File › Activate fonts for document, so the document still has them after a restart (while WBFonts starts at sign-in, which WBFonts offers once).
- **The family dot shows each state.** All styles Permanent: green. All Temporary: yellow. Mixed: the dot is split into a slice per state, empty part last, so some Permanent and some off is half green, some Temporary and some off is half yellow, and Permanent with Temporary is half green, half yellow.
- **Converted PostScript Type 1 fonts get the usual Windows names.** Regular, Italic, Bold and Bold Italic share the family name (Bold is "Badhouse" / Bold, with the bold flags set); other weights are families of their own ("Badhouse Light" / Regular). Before, a Bold could come out as "Badhouse Bold" / Regular at weight 700. PostScript names don't change. Fonts converted earlier keep their names until converted again.

### Fixed

- **Fonts activated Temporary looked active after a restart** but weren't loaded. WBFonts tells a new sign-in from a restart of WBFonts itself by a registry key, which Windows doesn't always remove. The key now also records the boot time and the logon session, so Temporary fonts are marked not active after a restart or a new sign-in, as intended.
- **"Restart Photoshop to use it" appeared for OpenType PS fonts that Photoshop was using fine.** Photoshop picks up OpenType PS fonts activated while it runs; the plug-in now waits for them like any other font, and only asks for a restart if one never appears in Photoshop's list. The warning WBFonts showed when switching OpenType PS fonts with Photoshop open is gone for the same reason.

## 2026.11.28.5 — 2026-11-28

### Changed

- **Double-clicking a font or a family heading opens its family page at the Info tab,** instead of activating the font or opening and closing the family. Activate with the state dot at the start of the row or the buttons above the list; the arrow beside a family heading still shows its styles.
- **New fonts are studied for Find similar in the background,** a few seconds after they're added, and at start-up for any not studied yet (Windows and Adobe fonts too). Find similar no longer stops to study hundreds of fonts the first time; if a background pass is still running, it shows that pass's progress.

### Added

- **The Photoshop and InDesign panel keeps up with the document.** It shows the active document's fonts as they are now, checking again every few seconds while the panel is visible. Switching or closing documents updates it, and so does turning fonts on or off in WBFonts ("Not active"). A message about what the panel just did ("Activated 2 font(s).") has a ✕ to close it, and goes after 15 seconds or as soon as the fonts change. **↻ Check again** reads the document again, for example after editing its text.
- **A warning when OpenType PS fonts are switched while Photoshop is open.** If you turn OpenType PS fonts on or off in WBFonts while Photoshop is running, WBFonts explains that Photoshop needs a restart to use the change, and that until then a font turned off and back on misbehaves there. It asks once per Photoshop session ("Don't warn me again" turns it off); the status bar says so every time. When a Photoshop plug-in activates OpenType PS fonts, the notification says to restart Photoshop instead.

### Fixed

- **OpenType PS fonts in Photoshop:** "Could not complete your request because of a program error", wrong previews in the font menu, and "Selected font failed". Photoshop only reads OpenType PS (CFF) fonts when it starts, and a font of that kind turned off and on again while it runs stays broken until Photoshop restarts. TrueType fonts don't have this problem. When the plug-in activates an OpenType PS font, the panel now says "Restart Photoshop to use it" instead of "Activated", and doesn't offer to switch text to it. The fonts stay active, so after the restart they work. InDesign isn't affected.

## 2026.11.28.4 — 2026-11-28

### Added

- **Move columns by dragging their headings,** in the font list (Name and Preview included) and in the Google Fonts catalog. The order is remembered.
- **The Google Fonts catalog sorts, resizes and chooses its columns** like the font list: click a heading to sort by it (again to reverse), drag its edge to resize, and right-click the headings to show or hide columns or go back to most popular first.
- **A folder dropped on a library or set becomes a set** named after the folder, inside the library or set it was dropped on, holding the folder's fonts. Fonts already in the library still go into the set, and a set of that name already there is used instead of making another. This works when dropping on a library or set in the sidebar, or on its font list.

### Changed

- **Deleting a set asks what happens to its fonts:** keep them in the library (only the set goes), or remove them from WBFonts as well. Fonts that are also in another set are always kept, in the library and in that set. Windows, Adobe and Google fonts are only unlinked from the library.
- **Permanent is the highlighted activation button,** instead of Temporary, above the font list and in the details panel.
- **The search box names what it searches:** "Search in Studio", "Search in Favorites", or "Search all fonts" on All fonts. Search has always narrowed whatever is chosen on the left; the old hint said "Search all fonts" everywhere.

## 2026.11.28.3 — 2026-11-28

### Changed

- **The search box is at the top of the font list,** above the library's name, instead of in the title bar.

### Fixed

- **A font the plug-in reported as "Activated" still showed as missing in Photoshop** (in brackets in the font menu). WBFonts had matched it to a font in your library that has a slightly different PostScript name, such as `Badhouse-Bold` for a document that asks for `BadhouseBold`. Adobe apps only accept the exact name. The panel now says "Activated as Badhouse-Bold" and offers **Use the activated font**, which switches the document's text to it. In Photoshop, layers that mix several fonts are left for Type › Manage Missing Fonts; in InDesign, styles and text are both switched.
- **The panel's icon was still a blank square.** Photoshop and InDesign add "@1x" and "@2x" to an icon's file name, so the icons are now named that way.

### Added

- **The panel names problems more precisely:** a PostScript Type 1 font (which Adobe apps no longer load), and a font Photoshop hasn't listed yet.

## 2026.11.28.2 — 2026-11-28

### Fixed

- **"Selected font failed during last operation" in Photoshop, and fonts drawn blank in its font menu.** Photoshop keeps listing a font that was turned off while it was running, so the plug-in thought the font was there and did nothing. The plug-ins now ask WBFonts about every font a document uses, and activate any that are in your libraries but not active, whatever Photoshop or InDesign believes.
- **The panel's icon was a blank square** in Photoshop's panel dock. It now has a line icon that suits light and dark themes.
- **The panel can be resized**, and its button is shorter ("Activate document fonts").

### Added

- **A notification when a plug-in activates fonts.** WBFonts shows a Windows notification naming the fonts and the document they were activated for, and says so in its status bar.
- **The panel lists every font the document uses** with what happened to it, problems first. Fonts that come with Photoshop or InDesign are marked as such instead of "Not in WBFonts".

## 2026.11.28.1 — 2026-11-28

### Added

- **Photoshop and InDesign plug-ins** (File › Install Adobe plug-ins…). While WBFonts is running, they activate the fonts a document needs as it opens, from your libraries (Temporary).
  - **Photoshop** (2024 or later) reads the fonts its text layers use, activates the ones Photoshop doesn't have, and updates the text layers once Photoshop sees them.
  - **InDesign** (2023 or later) activates the fonts it reports missing or substituted, then asks InDesign to look for new fonts.
  - Each adds a panel, **Plugins › WBFonts for Photoshop** (or InDesign), with a button to check the open document, a switch to stop checking documents as they open, and what happened to each font.
  - WBFonts installs them through Creative Cloud for your account; no Adobe Exchange listing or developer tool is needed. The .ccx files are kept in the data folder's "Adobe plug-ins" folder, and `wbfonts-cli adobe-plugins [--install]` builds (and installs) them from the command line.
  - **After installing or updating WBFonts,** it offers to install the plug-ins (or update them when this version has newer ones) if Photoshop 2024 or InDesign 2023 or later is installed. It asks once per version of the plug-ins; "Not now" leaves them to File › Install Adobe plug-ins….
  - Illustrator has no plug-in. For Illustrator files, or to avoid the Missing Fonts dialog that appears before a plug-in can act, use File › Activate fonts for document.

### Changed

- **The local connection also answers on IPv6** ([::1]), because Adobe plug-ins connect to "localhost", which can resolve to IPv6.

## 2026.11.27.11 — 2026-11-27

### Added

- **Activate fonts for document** (File menu, or drop the file on the window). WBFonts reads the fonts an InDesign (.indd, .idml), Illustrator (.ai), Photoshop (.psd, .psb), PDF or EPS file uses, without opening the app. It activates (Temporary) the ones in your libraries, says which were already available and which aren't in WBFonts, and offers to open the document. Because the fonts are active before the app opens the file, its Missing Fonts dialog doesn't appear.
  - **How fonts are matched:** by PostScript name, then the same name ignoring spacing and case, then family and style. When there are duplicates, WBFonts prefers one already active, then OpenType or TrueType over PostScript Type 1 (which Adobe apps no longer load), then the newest version.
  - **From the command line:** `wbfonts-cli document-fonts FILE [--activate]` lists a document's fonts and finds (or activates) them.
- **A local connection for Adobe plug-ins.** While WBFonts runs, it listens on this PC only (127.0.0.1, port 48620) for "resolve" and "activate" requests. A client needs the key in `bridge.json` in the data folder, and web pages are refused. Photoshop and InDesign plug-ins that use it are the next step.
- **The state dot sets activation.** Click the dot at the start of a font row (or a family heading, for every style) and choose **Permanent**, **Temporary** or **Disabled**. A tick marks the current state. Windows and Adobe fonts say who controls them instead.
- **Preview is a column like the others.** Drag its edge to give it a width, or hide it from the column menu. Until it's given a width, it fills the room the other columns leave.

### Changed

- **"Activate" is now Temporary and "Keep active" is now Permanent**, matching Monotype Connect. This applies to the action bar, the details panel, the Edit menu, the right-click menus and the font status. The details panel has a button for each: Temporary, Permanent and Deactivate.
- **Column layout:** columns sit side by side from the left with the widths you give them, and the list scrolls sideways when they're wider than the panel. The headings scroll with it.
- **Activation order:** after making fonts Permanent for the first time, the list shows the change before WBFonts asks about starting at sign-in.

### Fixed

- **Menu ticks:** menus showed no tick for options that are on, in the column menu, the search field menu and View > Details panel.
- **Resizing columns to the right of the preview:** dragging an edge didn't follow the mouse and kept growing the column. Every edge now follows the mouse.

## 2026.11.27.10 — 2026-11-27

### Fixed

- **Opening another library database** (File > Open recent, Open, New or Save as) while fonts were active showed "WBFonts ran into a problem: ExecuteScalar can only be called when the connection is open." Switching unloads the old database's fonts. The old window then tried to update its font counts from the database that had just closed. It now stops listening as it closes, and a list still loading during the switch is dropped quietly.

### Added

- **Columns you choose, resize and sort by.**
  - **Choosing:** the button at the right end of the column headings, or a right-click on them, lists the columns: Style, Family, Type, Foundry, Designer, Classification, Weight, Width, Glyphs, Version, Library, Status, Added, PostScript name and File.
  - **Resizing:** drag a heading's right edge, the Name column's included.
  - **Sorting:** click a heading to sort by it, and click again to reverse. In the Families view, whole families sort together and each keeps its styles in order. Empty values go last. **Original order** in the column menu goes back to WBFonts' own order.
  - Your choices, widths and sort are remembered. When the list is too narrow for every chosen column, the last ones step aside so the preview stays readable.
- **Shift-click selects a range** from the last font or family you clicked to the one you Shift-click, across font rows and family headings alike. Add **Ctrl** to add the range to what's already selected.
- **Choose which sources to show in All fonts and smart sets** such as **Active fonts**. Switches under the title turn **Your libraries**, **Windows**, **Adobe** and **Google** on and off, each with how many of the view's fonts it holds. Each view remembers its own choice.
- **Clean up PostScript fonts…** is in the font list's right-click menu when the selection includes PostScript fonts.

### Changed

- **Rename libraries, sets and smart sets in place.** The name turns into a text box right in the sidebar, with the whole name selected. **Enter** or clicking elsewhere keeps the new name, and **Esc** puts the old one back. It starts from **F2**, from **Rename** in the row's right-click menu, or from the **Library** menu. The Library menu says what it will rename ("Rename library", "Rename set") and is grayed out when the selection can't be renamed.

## 2026.11.27.9 — 2026-11-27

### Added

- **Clean up PostScript fonts** (Library menu). Finds the PostScript Type 1 fonts in your libraries (or among the selected fonts) and shows what it will do before doing it:
  - **Fonts with an OpenType or TrueType copy are retired.** A copy is matched by PostScript name, or by family and style. The copy takes the PostScript font's place in your sets, libraries, tags, favorites and notes, and is activated if the PostScript font was active.
  - **Fonts with no modern copy can be converted to OpenType (.otf).** The new file is written into the folder the font is in now and replaces it in WBFonts. Outlines, widths, accented letters, kerning (from the .afm or .pfm), and the names and Bold/Italic grouping Windows used for the font all carry over. Screen hinting doesn't.
  - **Nothing is deleted.** The PostScript files (.pfb, .pfm, .afm, .inf) move to a dated folder under "Retired PostScript fonts" in the data folder, with a list of where each came from. **Open retired PostScript fonts** in the Library menu opens it.
  - PostScript fonts installed in Windows are left alone.
- `wbfonts-cli convert-type1 FONT.pfb [OUT.otf]` writes an OpenType copy of a Type 1 font without changing anything else.
- **Ctrl copies when you drop fonts on a set.** Dragging fonts from one set to another moves them: they leave the set you dragged from. Hold **Ctrl** as you drop to copy them instead, so they stay in both. Copying fonts from another library links them there and leaves them in their own library.

### Fixed

- **Right-click on libraries and sets.** Right-clicking a library or set showed the menu for the **Libraries** heading (New library, New library database) instead of its own. Libraries now offer New set, Add fonts, Relink, Rename and Delete library. Sets offer New set inside, Rename, Move to, Activate, Deactivate and Delete set.
- **The sidebar no longer offers New library database.** It's still in the **File** menu.
- **Dragging a selection.** Pressing on a selected family heading no longer cuts a multi-family selection down to one family. Pressing on a selected row with Ctrl no longer drops it from the selection. Either way, the whole selection drags. A plain click still selects just what you clicked.
- **Delete inside a set** takes the selected fonts out of that set only. They stay in the library. Before, Delete removed them from WBFonts. **Remove from this set** in the right-click menu does the same.
- Pointing at a library or set in the sidebar no longer makes its row taller, which nudged every row below it. The **+** that appears now fits inside the row.

## 2026.11.27.8 — 2026-11-27

### Added

- **Link Windows, Adobe and Google fonts into your libraries.**
  - **How:** drag them onto a library or set, or use **Add to set** or **Move to library**. The library then refers to them, like a shortcut. The font stays in Windows, Adobe Fonts or Google Fonts, and nothing is copied or moved.
  - **How links look:** a linked font shows a link icon after its name, and a linked family's heading says where it's linked from.
  - **Removing:** removing a linked font from a library (Delete, or **Remove from WBFonts**) only removes the link and its place in that library's sets. The font itself is untouched.
  - **Your own fonts:** fonts already in your libraries still move to the library or set you drop them on.

### Changed

- The sidebar keeps libraries and sets open or closed as you left them when it refreshes, for example after a drop. Before, it folded them up.
- Family headings in the font list are announced by name to screen readers and other assistive tools.

## 2026.11.27.7 — 2026-11-27

### Added

- **A + on libraries and sets.** Point at a library or set in the sidebar, or select it, and a **+** appears beside its name. Click it to make a set (a sub-folder) inside it. Sets nest to any depth. The dialog names where the new set goes, e.g. "New set in Studio".

- **Drag fonts into libraries and sets.**
  - **Starting a drag:** drag any font row, a whole selection, or a family heading in the Families view.
  - **Dropping:** drop on a library to move the fonts there, or on a set to add them. Fonts from another library move into the set's library first, because a set only holds its own library's fonts.
  - **While dragging:** the row you're over gets an accent outline, closed libraries and sets open after a moment so you can reach the sets inside, and the status bar says what a drop will do.
  - **Which fonts:** only fonts in your libraries can be dragged. Windows, Adobe and Google fonts stay with their services.
  - **Selections:** pressing on a selection no longer collapses it to one row, so the whole selection drags.
  - **Font files from Explorer:** dropped on a set, they're added to that set as well as its library.

### Changed

- **Add to set**, **Move to library** and **New set** with fonts selected now follow the same rules as dragging. Fonts from another library move into the set's library first, and Windows, Adobe and Google fonts are left out.

### Fixed

- Dialogs such as **New library** had a black strip along their right and bottom edges. They now fit their content exactly and stay centered.

## 2026.11.27.6 — 2026-11-27

### Changed

- **A new main window.** The toolbar row is gone, and the window follows the "WBFonts UI refresh" design:
  - The search box sits in the middle of the title bar, with the field picker, a Ctrl F hint and the clear button. The library database's name and the counts are on the right, with the active count in the accent color.
  - Above the list, an action bar shows how many fonts are selected and has Activate, Keep active, Deactivate and a **…** button that opens the same menu as right-clicking. The preview text and size are on its right. When the list is narrow, the preview controls move to their own line and Keep active and Deactivate become icon buttons.
  - The list never scrolls sideways. The preview takes the room that is left, and the Library, Foundry and Type columns drop out as the list narrows.
  - Each row has a state dot: hollow when not active, filled when active, and half filled for a family with only some styles active. A favorite shows a star after its name, and family rows show their style and active counts under the name. An arrow at the end of a row opens the family page.
  - The details panel was redesigned. It shows a sample, how much of the selection is active, Activate and Deactivate buttons, **Open family page**, the details, and tags with **+ Add tag**. It has separate layouts for one font, a whole family, and a mixed selection. Tags shown for several fonts are the ones they all share.
  - **Add fonts** moved to the bottom of the sidebar, and the status bar lists the main shortcuts.

### Added

- **Choose what to search.** The button at the left of the search box picks the field to search: All fields, Name, PostScript name, Family, Style, Foundry, Classification, Type, Tags or Notes. The hint shows the choice ("Search by foundry"), and WBFonts remembers it. A smart set saved from a search keeps the field it searched.
- **Clear search.** An **×** at the right of the search box clears it, and so does **Esc** while typing.
- **Hide the details panel.** The panel button beside **Fonts / Families**, **View > Details panel**, or **Ctrl+I** hides the details panel on the right and gives its room to the font list. WBFonts remembers whether it was shown and how wide it was.

### Changed

- **All fonts** now lists every font WBFonts knows: your libraries plus Windows Fonts, Adobe Fonts and downloaded Google Fonts. The counts in the title bar include them too.
- The built-in smart sets (**Active fonts**, **Recently added**, **Duplicates**, **Problem fonts**) now cover the font services as well as your libraries. Existing library databases are updated when opened. Smart sets you saved yourself are unchanged.
- Windows and Adobe fonts are dated by when their files arrived on this PC, so **Recently added** isn't filled with every installed font the first time WBFonts reads them.
- The "active" count in the title bar counts fonts rather than font files, so it matches **Active fonts**.
- A search in **All fields** now also looks in notes and in the font type.

### Fixed

- A smart set saved from a search showed every font while the search box was empty. It now keeps its own search, and anything typed narrows it further.

## 2026.11.27.5 — 2026-11-27

### Added

- **Libraries and sets.** A **+** on the Libraries heading makes a library. Right-click a library or set to add a set inside it, rename it, delete it, or move a set with **Move to**. Sets nest to any depth. Drag a set onto another set of its library to put it inside, or onto the library to move it to the top. In the sidebar, **F2** renames and **Delete** deletes; the **Library** menu has Rename and Delete too. Deleting a set says how many sets inside it go with it, and never removes fonts. Your own smart sets can be renamed.
- **Library databases.** **File** has **New**, **Open**, **Open recent**, **Save**, **Save as** and **Close** for the database that holds your libraries, sets, tags and activations. The title bar shows which one is open.
  - New, Open and Close take the open database's fonts out of Windows first. Open it again in the same sign-in and they all come back; after a restart, the fonts kept active come back.
  - Save (Ctrl+S) leaves the file complete on its own; changes are still saved as you make them.
  - Save as copies the database and its vault, so the two never share font files, and switches to the copy.
  - With no database open, a start window offers New, Open and recent databases.
  - New databases are `.wbfonts` files with a "<name> Vault" folder beside them. The original `wbfonts.db` is unchanged.
- `wbfonts-cli` uses the database the app has open, or one named with `--catalogue FILE`.

### Fixed

- A file that is not a WBFonts database is refused when opened, and is not changed.

## 2026.11.27.4 — 2026-11-27

### Added

- **Families view.** A Fonts | Families switch above the font list. Families shows one heading per family: whether it is active, how many styles it has, which library it is in, and a preview in its Regular style. Expand a family to see its styles. Click a heading to select the whole family, so Activate, Keep active and Deactivate act on all of it; Ctrl+click adds or removes a family. The choice is remembered.
- **Family page**, laid out like Monotype Connect's. Open it with **View family** on a family heading, the link under a font's name in the details pane, or **View family** in the right-click menu. One style leads with a large preview, its favorite star and an activation pill, and three tabs sit beneath:
  - **Info**: name, PostScript name, family, style, classification, tags, designer, type, version, weight and width, foundry, library, where the file is kept, notes and copyright.
  - **Glyphs**: every character the style maps, with a link to the full glyph browser.
  - **Styles**: every style in the family with its own preview, favorite star and activation pill. Click a style, or its View info link, to make it the lead.
- Back or Esc returns to the list. While the page is open, the toolbar's Activate, Keep active and Deactivate act on the whole family.
- Searching in **All fonts** now covers Windows Fonts and Adobe Fonts as well as your libraries, and counts matching Google Fonts families you have not downloaded yet.

### Fixed

- The details pane said "1 families" for a selection within one family.

## 2026.11.27.3 — 2026-11-27

### Added

- WBFonts checks GitHub for a newer release shortly after it starts and every six hours while it runs. When there is one, an **Update available** button appears in the title bar.
- **Help › Check for Updates…** asks now and says what it found, with a link to the release notes.
- Updating downloads the installer while you keep working, checks it against the SHA-256 GitHub publishes, then asks before closing. WBFonts closes, Windows asks for permission to install, and WBFonts opens again. Fonts you have activated stay active.
- If an update does not install, WBFonts says so the next time it starts and offers it again.
- `wbfonts-cli check-update [--download]` does the same check from the command line.

### Notes

- The releases are private, so the computer needs a GitHub sign-in that can see them: the GitHub CLI's (`gh auth login`), or an access token in the `WBFONTS_GITHUB_TOKEN`, `GH_TOKEN` or `GITHUB_TOKEN` environment variable. Without one, the automatic check stays quiet and Check for Updates explains what is missing.
- This is the same update mechanism as WBTunes and WBDAW.

## 2026.11.27.2 — 2026-11-27

The first release.

### Fonts and libraries

- Libraries and nested sets, with drag and drop of files and folders. Fonts are copied into the WBFonts vault or left in place, your choice in Settings.
- Reads TrueType, OpenType, collections and PostScript Type 1. A font already in a library is recognized by its content and not added twice, even under another file name.
- Search by name, foundry, classification or tag, and save a search as a smart set. Built-in smart sets for active fonts, favorites, recently added, duplicates and problem fonts.
- Favorites, tags, notes and classifications per font.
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

- Google Fonts: browse the whole catalog, download any family, and use it like any other font. Only the family name is sent to Google.
- Adobe Fonts: fonts synced by Creative Cloud appear automatically, read-only, split into those active for every Windows app and those available only inside Adobe apps.
- Windows fonts: listed read-only, and can be turned off and back on without moving any file. Fonts Windows relies on are refused, and one command turns everything back on.

### Moving and sharing

- Import from Monotype Connect, Extensis Connect Fonts and Suitcase Fusion: libraries, sets, favorites and classifications. The Monotype vault is only read.
- Relink: point a library at your own copies of its fonts. WBFonts searches a folder and its subfolders, matches fonts by content, and keeps every font's sets, favorites, tags and notes.
- Collect for output: copies fonts into a folder or zip with a report. Adobe fonts are listed but not copied.
- Vault archives: one file with the catalog and the vault's fonts. Restoring moves the current catalog and vault into a Backup folder rather than deleting them.

### Appearance and install

- The Warm Butter glass look shared with FrameGrabber and VideoTrimmer: System, Light and Dark themes with seven accents, and the title bar merged with the menu bar.
- App icon in the same style as the other Warm Butter apps: a butter card with an "A" on a dark tile.
- Setup installs to `C:\Program Files\WarmButter\WBFonts` and needs no .NET runtime. The `wbfonts-cli` command-line tool is optional.

### Known limits

- Document auto-activation plug-ins for Adobe apps, and activating a set when a particular application starts, are not built.
- Turning off a font installed for all users, and restoring an archive from inside the app, were tested through the engine but not end to end on a real machine before this release.
- The Light theme and the non-default accents use FrameGrabber's values unchanged and were not checked visually in WBFonts.
