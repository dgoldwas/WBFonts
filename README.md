<p align="center">
  <img src="src/WBFonts.App/assets/WBFonts-icon.png" width="96" alt="WBFonts icon">
</p>

<h1 align="center">WBFonts</h1>

<p align="center">
  <strong>Every font you own, in one place, switched on only when you need it.</strong><br>
  A font manager for Windows that keeps your fonts in libraries and sets, and shows Google Fonts and Adobe Fonts alongside your own.
</p>

<p align="center">
  <a href="https://github.com/dgoldwas/WBFonts/releases/latest"><strong>⬇ Download for Windows</strong></a>
  &nbsp;·&nbsp;
  <a href="#what-it-does">Features</a>
  &nbsp;·&nbsp;
  <a href="docs/FAQ.md">FAQ</a>
  &nbsp;·&nbsp;
  <a href="CHANGELOG.md">What's new</a>
  &nbsp;·&nbsp;
  <a href="https://warmbutter.com">Warm Butter Design</a>
</p>

![WBFonts showing the Display & Script library as specimens: Abril Fatface, Anton and Archivo Black each set large across the window, with Abril Fatface selected and its Temporary, Permanent and Deactivate choices showing](docs/screenshots/hero.png)

Installing every font you might need slows Windows down, clutters every font menu, and leaves you guessing which version of a font a document used. WBFonts keeps your fonts out of Windows until you ask for them: browse and compare everything you own with live previews, then activate just the ones the job needs.

It's made for designers, studios and anyone moving off Monotype Connect, Extensis Connect Fonts or Suitcase Fusion, who wants their libraries, sets and favorites to come with them.

## Why WBFonts

**🔤 See the fonts, not a spreadsheet.** The Specimens view sets your sentence in every font, large and across the whole window, with the name, classification and foundry above it. Point at one to activate it right there.

**📚 Organized the way you work.** Libraries hold fonts; sets group them by client, project or style and nest as deep as you like. Switch between a list of every style, one row per family, and specimens, and open any family for all its styles side by side.

![The Studio library grouped by family, with Figtree selected](docs/screenshots/families.png)

**⚡ Active only when you need it.** *Temporary* lasts until you sign out; *Permanent* comes back every time WBFonts starts. Looking at a font never activates it, and a font that would clash with one already active is caught before it does.

![The family page for Plus Jakarta Sans, with three of its fourteen styles active](docs/screenshots/family.png)

**🔍 Find the font that looks like that one.** Select any font and WBFonts ranks the 200 closest matches by their letterforms, across your libraries, Adobe Fonts and Windows.

![Fonts similar to Playfair Display Bold, most alike first](docs/screenshots/similar.png)

**🌐 Google Fonts and Adobe Fonts built in.** Browse all of Google Fonts, most popular first, and download a family in one click. Fonts Creative Cloud has synced appear by themselves and stay up to date.

![The Google Fonts catalog, most popular first](docs/screenshots/google.png)

**✨ Looks at home on Windows 11.** The Warm Butter glass interface, in light or dark, with seven accent colors.

![WBFonts in the light theme with the Sky accent, showing the Posters set](docs/screenshots/light.png)

<table>
  <tr>
    <td width="62%"><img src="docs/screenshots/glyphs.png" alt="The glyph browser showing EB Garamond Italic"></td>
    <td width="38%"><img src="docs/screenshots/settings.png" alt="Preferences: pages down the left side, with the theme and seven accents"></td>
  </tr>
  <tr>
    <td align="center"><sub>Every character a font has, by Unicode block, ready to copy</sub></td>
    <td align="center"><sub>Pick a theme and accent, and how added fonts are stored</sub></td>
  </tr>
</table>

**🧳 Brings your old library with it.** Import libraries, sets, favorites and classifications from Monotype Connect, Extensis Connect Fonts or Suitcase Fusion, then relink them to your own copies of the fonts.

**📦 Ready to hand off.** Collect fonts into a folder or zip with a report for a printer or colleague, or pack your libraries and their fonts into one archive to back up or move computers.

## Get started in a minute

1. **[Download the installer](https://github.com/dgoldwas/WBFonts/releases/latest)** (`WBFonts-<version>-Setup.exe`) and run it.
2. Open WBFonts and drop font files or folders onto the window, or choose **File › Import from Monotype Connect…**.
3. Select the fonts you need and press **Temporary** to use them until you sign out, or **Permanent** to have them back every time WBFonts starts.
4. Go to your other app: the fonts are in its font menu. Press **Deactivate** when you're done with them.

Windows 10 or later, 64-bit. See [Install](#install) for details.

<sub>Screenshots show a demo library of fonts from <a href="https://fonts.google.com/">Google Fonts</a>, under the <a href="https://openfontlicense.org/">SIL Open Font License</a>; Adobe Fonts and Windows Fonts are those of the PC they were taken on. <code>tools/make-screenshots.ps1</code> builds it and renders the screenshots again.</sub>

---

## Contents

- [Install](#install)
- [What it does](#what-it-does)
- [Using it](#using-it)
- [Questions and help](#questions-and-help)
- [Command line](#command-line)
- [Where things live](#where-things-live)
- [Building](#building)
- [How it works](#how-it-works)
- [Limits and things not built yet](#limits-and-things-not-built-yet)
- [License](#license)

## Install

Download `WBFonts-<version>-Setup.exe` from the [latest release](https://github.com/dgoldwas/WBFonts/releases/latest) and run it.

- Installs to `C:\Program Files\WarmButter\WBFonts`, like the other Warm Butter apps.
- Needs Windows 10 or 11 (64-bit) and the Microsoft .NET 8 Desktop Runtime. Setup installs the runtime from Microsoft if it isn't already there (it needs the internet for that, once); other Warm Butter apps share it, so WBFonts itself is only a few megabytes.
- Setup puts WBFonts in the Start menu, in the WarmButter folder. A desktop shortcut and the `wbfonts-cli` command-line tool are optional tick-boxes, off to begin with.
- Uninstalling removes the program and its start-at-sign-in entry. Your library database, your font folder and your fonts are left alone. So is the .NET runtime, which other apps may use; remove it from Windows Settings if nothing needs it.

Closing the window leaves WBFonts in the notification area. Use **File › Exit WBFonts** or the tray menu to quit.

## What it does

| | |
|---|---|
| **Libraries and sets** | Fonts live in libraries; sets group them and can nest. A font can be in any number of sets. |
| **Activation** | *Temporary* lasts until you sign out or restart. *Permanent* comes back each time WBFonts starts. |
| **Live previews** | Drawn straight from the font file, including PostScript Type 1. Looking at a font never activates it. |
| **Specimens view** | Each font's sample across the whole list, large and unclipped, with Temporary, Permanent and Deactivate on the row. |
| **Google Fonts** | The whole catalog is browsable; download a family and it behaves like any other font. |
| **Adobe Fonts** | Fonts synced by Creative Cloud appear automatically, read-only. |
| **Windows fonts** | Listed read-only, used to catch name clashes, and can be turned off and back on. |
| **Find similar fonts** | Ranks every font by how much its letterforms look like the selected one. |
| **Glyph browser** | Every character a font has, by Unicode block, with copy buttons. |
| **Search and smart sets** | Search by name, foundry, classification or tag; save a search as a smart set. |
| **Favorites, tags, notes, classifications** | Per font. |
| **Correct font details** | Fix a font's family, style, weight, width, slope, foundry or classification inside the font file itself; the file moves to match, and the original is kept. |
| **Relink** | Point a library at your own copies of its fonts, found by searching a folder. |
| **Import from Monotype Connect** | Also Extensis Connect Fonts and Suitcase Fusion: libraries, sets, favorites, classifications. |
| **Collect for output** | Copies fonts into a folder or zip with a report, to hand to a printer or colleague. |
| **Vault archives** | One file holding your libraries and the fonts in the font folder, for backup or moving computers. |
| **Several computers, one library** | Share a library through a font folder your sync program mirrors: fonts, sets, tags, favorites and notes stay in step on each PC. |
| **Themes** | The Warm Butter glass look: System, Light or Dark, with seven accents. |
| **Updates** | Notices new releases and installs them on request. |

## Using it

### Getting started

1. **Add your fonts.** Drop font files or folders onto the window, or choose **File › Add a folder of fonts…**. Coming from Monotype Connect, Extensis Connect Fonts or Suitcase Fusion? Choose **File › Import from Monotype Connect…** instead, which brings your libraries and sets too.
2. **Look around.** Choose a library or **All fonts** in the sidebar, and type your own words in the preview box to see them in every font. Looking at a font doesn't activate it.
3. **Activate what you need.** Select fonts and press **Temporary** to use them until you sign out, or **Permanent** to have them back every time WBFonts starts. They're then in the font menus of your other apps.
4. **Switch them off** with **Deactivate** when the job is done. They stay in your library.

Good to know next:

- [Libraries and sets](#libraries-and-sets) keep the fonts for each client or job together.
- [Google Fonts](#google-fonts) can be browsed and downloaded without leaving WBFonts, and your [Adobe Fonts](#adobe-fonts) are listed beside them.
- [Fonts for Adobe documents](#fonts-for-adobe-documents) activates the fonts a document needs, so you don't have to find them yourself.
- **Edit › Undo** (**Ctrl+Z**) takes back a mistake, removing fonts included.
- [Vault archives](#vault-archives) back everything up in one file.

If something isn't working, see [Troubleshooting](docs/FAQ.md#troubleshooting).

### The main window

- **The sidebar**, on the left, chooses what you see: **All fonts**, your **Smart sets**, **Similar fonts** once you've searched for some, your **Libraries** with their sets, and **Font services**: Google Fonts, Adobe Fonts and Windows Fonts. **Add fonts** is at the bottom.
- **The list**, in the middle, shows the fonts of the row you chose. The search box, the preview sentence and its size, and the switch between Fonts, Families and Specimens are above it, with the **Temporary**, **Permanent** and **Deactivate** buttons.
- **The details panel**, on the right, describes what you selected. **Ctrl+I** hides it or brings it back.
- **The dot** at the start of a row shows whether a font is active. Click it to choose Permanent, Temporary or Disabled.

The library database that's open is named at the top of the window, beside how many fonts you have and how many are active. The gear at the top right opens Preferences. Right-click a font, library or set for what you can do with it.

WBFonts reopens where you left it, at the same size. Closing the window leaves it running in the notification area, by the clock: click its icon to open the window again, or right-click it for **Deactivate all fonts** and **Exit**.

### Adding fonts

Drop font files or folders anywhere on the window, or use **Add fonts**, **File › Add fonts…** or **File › Add a folder of fonts…**. Dropped while a library or set is showing, or onto its row in the sidebar, each folder becomes a set named after it. TrueType, OpenType, collections (`.ttc`, `.otc`) and PostScript Type 1 (`.pfb` with its `.pfm`) are read.

By default fonts are copied into the font folder, so they keep working if the originals move. Turn that off in **Edit › Preferences** to have WBFonts point at fonts where they are instead. A font that's already somewhere in the font folder is added where it is, never copied beside itself. A font whose exact content is already in the library is recognized and not added twice, even under another file name.

### The font folder

The font folder is where WBFonts keeps its fonts: the ones copied into it, in folders by family (`A\Alegreya\…`). It starts as `Vault` beside the library database; choose your own in **Edit › Preferences › Font folder › Change…** and everything in it moves there. Active fonts are switched off while their files move, then back on. Fonts you added without copying stay where they are. **Tools › Search folder for fonts…** starts in the font folder, and **Library › Open font folder** opens it in Explorer.

Its **Deleted** folder holds what WBFonts sets aside instead of deleting for good. Nothing in it is part of the library, and folder searches skip it:

- **Deleted fonts**: fonts you deleted, in a dated folder for each time, with a list of where every file was.
- **Retired PostScript fonts**: Type 1 files replaced by OpenType or TrueType fonts in **Library › Clean up PostScript fonts…**.
- **Originals of corrected fonts**: each file as it was before **Correct details…**. **Put back the original font…** needs these.

**Delete font files…** (right-click, or **Shift+Delete**) takes the selected fonts out of WBFonts and moves their files to `Deleted\Deleted fonts`, after a warning that says what happens. A font from inside the font folder keeps its place below it there; one from elsewhere keeps its full path, so nothing collides. A collection file goes as a whole, and a PostScript font's `.pfm`, `.afm` and `.inf` go with it. Windows, Adobe and Google fonts are never deleted. **Edit › Undo** (**Ctrl+Z**) moves the files back; later on, move a font's files out and add them again.

**Remove from WBFonts** (**Delete**) takes the selected fonts out of WBFonts without touching any file, copies in the font folder included, so it doesn't ask first. In a set, **Delete** takes fonts out of the set instead.

### Verify

Two checks in **Tools**, each listing what it finds worst first (errors, then warnings, then notes), with **Fix all** for what can safely be fixed and **Save report…** for the rest.

- **Verify database…** checks every font in your libraries against its file. It finds files that are missing (and marks them, so **Problem fonts** lists them), files moved elsewhere in the font folder (found by their content: **Fix** points the library at the new place), files replaced or edited since they were added (**Fix** reads them again, keeping their sets, tags and notes), PostScript fonts without their `.pfm`, and kept originals of corrected fonts that have gone. It reads only the fonts in your libraries, and only a file that looks different from when it was added, so it takes seconds however big the font folder is.
- **Verify font folder…** reads every file in the font folder: that each font opens, that nothing inside it is damaged (tables cut short or missing, a glyph index pointing outside the glyphs, no Windows names or character map), and that Windows will load it. It loads each font privately for a moment, so no other app sees it. It also finds duplicate copies, font files that no library holds (**Fix** adds them to the library you're looking at), and files that aren't fonts, such as a Mac's `.DS_Store` (**Fix** moves those to the Deleted folder). Licenses and other documents are left alone.

Nothing changes until you fix something.

### Undo

**Edit › Undo** (**Ctrl+Z**) undoes the last change to your library, then the one before, up to 50 changes back: removing fonts or deleting their files, putting fonts in a library or set (by dragging or from the menu), taking them out of a set, favorites, tags, notes, classifications, activating and deactivating, and making, renaming, moving or deleting libraries, sets and smart sets. Removed fonts come back with their sets, tags, favorites and notes, and active ones are switched back on. Ctrl+Z in a text box undoes typing there instead. Changes to the font files themselves have their own way back: **Put back the original font…** for **Correct details…** and **Move to family**. The list of changes is forgotten when WBFonts closes.

### Several computers, one library

If a sync program (FreeFileSync, a NAS client, Dropbox) keeps the same font folder on two or more of your computers, WBFonts on each of them can share one library through it. WBFonts never copies anything between computers itself; it works with whatever mirrors the folder.

**To set it up**

1. On the computer with the fonts, choose that folder in **Edit › Preferences › Font folder › Change…**, then tick **Share this library with my other computers** just below. Add the fonts to a library if they aren't in one yet (**File › Add a folder of fonts…**; fonts already in the font folder are added where they are).
2. Let your sync program copy the folder to the other computer.
3. On the other computer, choose its copy of the folder as the font folder. WBFonts sees the shared library there and offers to **Share it here**. It then takes in the fonts with their libraries, sets, tags, favorites, notes and classifications. Nothing needs importing.

Repeat steps 2 and 3 for each additional computer.

**What is shared, and what isn't**

| Shared on every computer | Each computer's own |
|---|---|
| Which fonts are in which library | What is active, and what stays active |
| Sets, their nesting, and what's in them | Windows fonts and Adobe Fonts (each PC has its own) |
| Tags, favorites, notes, classifications | Google Fonts downloads |
| Saved searches (smart sets) | Fonts added from outside the font folder |
| Corrections, and the originals to put back | Theme, columns and other settings |
| Removing or deleting a font | |

**How it behaves**

- **Fonts are known by their content, not their path.** The font folder can be `D:\Fonts` on one PC and `L:\Fonts` on another, and you can rearrange files inside it in Explorer: WBFonts follows a moved file and keeps its sets and tags.
- **Changes merge item by item.** You can add a tag on one computer and change a note on another. If two computers edit the same note, the change with the latest timestamp wins.
- **A missing file is never a decision.** If a file disappears, the font shows under Problem fonts and comes back when the file does. A font leaves the shared library only when you remove or delete it in WBFonts. An empty font folder (a drive not connected, a sync gone wrong) changes nothing.
- **New files are offered, not added.** Font files that turn up in the font folder without being in a library are counted in the status bar; **Library › Add new fonts from the font folder…** lists them. Copies of fonts already in a library aren't listed.
- **Active fonts load from their own copies**, kept beside the library database, so the files in the font folder are never held open. Your sync program can replace, move or delete them while a font is in use, and a change made on the other computer can't pull a font out from under an open document. The copy is refreshed at each sign-in.
- **Many removals ask first.** When another computer removed 20 or more fonts, or a library, WBFonts asks before doing the same here. Only its list changes; your sync program deals with the files.
- **Fonts whose files haven't arrived yet** wait: the status bar says how many, and they appear when the files do.

WBFonts looks again a few seconds after the folder or the library changes, and **Library › Sync shared library now** does it at once. While FreeFileSync is working in the folder, WBFonts waits for it to finish. Preferences lists the other computers and when each was last heard from.

Each computer writes its own `.wbstate` file in `<font folder>\.wbfonts\`. The file includes changes it has learned from other computers. For example, if a laptop syncs with your office PC and the office PC later syncs with your home PC, your laptop's changes can reach home too. Opening a copied database on a computer with a different Windows name gives that copy a new device ID.

For FreeFileSync, use **Two way** between each PC and the shared copy. Include the hidden `.wbfonts` folder and preserve file modification times. Leave recycle folders such as a NAS's `#recycle` out of it; WBFonts ignores them either way.

Run a big clean-up (such as **Clean up PostScript fonts…**) on one computer and let the sync finish before working on another. Every computer needs a version of WBFonts that can read the others' files; Preferences says so when one doesn't.

**Search folder for fonts** saves a separate `.wbfonts\folder-search.cache` in the searched folder. When you sync that folder, another computer can reuse results for files with the same relative path, size and modification time. If two PCs update the cache before syncing, keep either copy. WBFonts can rebuild it. This choice applies only to the cache. Keep every computer's `.wbstate` file.

### Searching and smart sets

Type in the search box (**Ctrl+F**) to narrow the list. A search looks in the sidebar row you're on, so choose **All fonts** to search everything. **Esc** clears it.

- The button at the left of the box chooses where to look: **All fields**, or only the name, PostScript name, family, style, foundry, classification, type, tags or notes.
- In All fonts and in smart sets, buttons above the list choose whether your libraries, Windows, Adobe and Google fonts are included.
- Searching All fonts also says how many Google families match that you haven't downloaded. **Browse Google Fonts** shows them.

**A smart set is a search that stays up to date.** Type a search, then choose **Library › Save search as smart set…**, or point at the **Smart sets** heading and press **+**. WBFonts has some to start with: **Active fonts**, **Favorites**, **Recently added**, **Duplicates**, **Problem fonts** (their files are missing) and **Corrected fonts**.

### Favorites, tags, notes and classifications

Select one or more fonts, then:

- **Edit › Favorite** marks them as favorites, which the **Favorites** smart set lists.
- **Edit › Add tag…**, or **+ Add tag** in the details panel, gives them a tag, such as a client's name. Search for the tag to find them again.
- **Notes** are at the bottom of the details panel when one font is selected.
- **Classify as** (right-click) changes how WBFonts sorts a font, such as serif, sans serif or script.

None of these change the font file.

### Libraries and sets

Libraries hold fonts; sets group fonts within a library, and sets nest inside sets to any depth. The **+** on the Libraries heading makes a library, and the **+** on a library or set makes a set in it. Drag fonts onto a library or set to move them there, or hold **Ctrl** to copy them. A font can be in several sets of its library. Right-click a library or set to add a set inside it, rename it, delete it, or (for a set) move it with **Move to**. Dragging a set onto another set of the same library puts it inside; dragging it onto the library moves it to the top. In the sidebar, **F2** renames and **Delete** deletes. The **Library** menu does the same for whatever is selected.

Deleting a set asks whether to **Keep fonts**, which removes only the set, or **Remove fonts**, which takes them out of WBFonts too; fonts that are also in another set stay. Deleting a smart set changes no fonts. Deleting a library removes its fonts from WBFonts. Font files are never touched by any of these, and **Ctrl+Z** brings back what you deleted.

### Library databases

Everything WBFonts knows (libraries, sets, tags, favorites and which fonts are active) is kept in one library database. **File** has **New**, **Open**, **Open recent**, **Save**, **Save as** and **Close**:

- Changes are saved as you make them. **Save** (Ctrl+S) also leaves the file complete on its own, ready to copy.
- **New**, **Open** and **Close** take the fonts of the open database out of Windows first. What was active is remembered: open that database again in the same sign-in and they all come back; after a restart, only the permanent ones do.
- **Save as** copies the database and its font folder to a new place, so the two never share font files, and switches to the copy.
- With no database open, WBFonts shows a start window with recent databases. It has the same menus as the main window; commands that need a database are grayed out until you open one. The original one is `wbfonts.db` in the data folder; others are `.wbfonts` files with a "<name> Vault" folder beside them, which holds their fonts.

### Three ways to see a list

The switch above the list chooses how fonts are shown, and WBFonts remembers it:

- **Fonts**: a table, one row per style, with the columns you choose. Best for sorting by foundry, version or date: click a heading to sort. Drag a heading to move it, or its edge to resize it, and right-click it to choose columns, go back to the original order or reset the columns.
- **Families**: one row per family; the arrow opens its styles.
- **Specimens**: your preview text in each font, large and as wide as the list, wrapping instead of being cut off. Above each sample is the font's name, classification and foundry. Point at a font, or select it, and **Temporary**, **Permanent** and **Deactivate** appear on its row, filled in for the state it's in, with **Family** to open its family page. They act on that font alone, whatever else is selected; the buttons above the list still act on the whole selection.

Specimens have their own size (16 to 144 px, 56 to start) and fold the details panel away to give the samples the room; **Ctrl+I** brings it back, and each view remembers whether it's shown. Lists of similar fonts can be shown as specimens too, most alike first.

### A family's page and its details

Double-click a font or family to open its page. **Info** has the details of the style you choose, **Glyphs** has its characters, and **Styles** shows your sentence in every style of the family. **Back** or **Esc** returns to the list.

The preview sentence above the list is yours to change: type in the box beside **Aa**, and set the size with the slider.

### Comparing fonts across libraries

Select up to eight styles and choose **Pin for comparison** in the details panel or the right-click menu. The tray stays below the list as you browse other libraries. Change the preview sentence or size to compare the same text in each font. Click **Compare** to fold the tray away, **×** to unpin one style, or **Clear all** to start over. Download a Google Fonts family before pinning its styles.

### Returning to fonts and searches

Click the history icon at the right of the search box to revisit one of the last eight fonts you selected individually or repeat a recent search in the current view. **Clear history** removes both lists. History and pins stay in memory until you switch databases or quit WBFonts.

### Activating

Select fonts, then use the buttons above the list, the **Edit** menu or the keyboard:

| Button | In the menus | Shortcut | Lasts |
|---|---|---|---|
| Temporary | Activate temporarily | Ctrl+O | Until you sign out or restart |
| Permanent | Activate permanently | Ctrl+Shift+O | Comes back each time WBFonts starts |
| Deactivate | Deactivate | Ctrl+K | |

**Edit › Deactivate all fonts** switches off everything WBFonts has activated. To activate fonts just for one document, see [Fonts for Adobe documents](#fonts-for-adobe-documents).

Click the dot at the start of a row to choose Permanent, Temporary or Disabled; double-clicking a font or family opens its family page. The fonts in one collection file (`.ttc` or `.otc`) always switch on and off together.

Windows forgets activated fonts at sign-out. WBFonts turns the permanent ones back on when it starts, so turn on **Start WBFonts when I sign in** in Preferences if you use them; WBFonts offers this the first time.

**Conflicts.** A font is refused if one with the same PostScript name is already active. If the active one was activated by WBFonts you can replace it. A font installed in Windows or active through Adobe is never overridden; turn the Windows one off first if you need your version.

### Google Fonts

**Google Fonts › Browse all families** lists the catalog, most popular first, with a category filter. *Download* puts a family in the Google Fonts library; *Download and activate* does both. Each style comes as its own file when Google offers that, since every app understands those; otherwise the family comes as a variable font. Each family's license file is saved beside it.

**Deactivating a Google font deletes it.** Its downloaded file goes from the font folder, for good rather than to the Deleted folder, and it leaves the library and any sets it was in. When a family's last style goes, its folder and license go too. Download it again from Browse all families whenever you need it. **Deactivate all fonts** and closing a library database only switch Google fonts off.

The **Preview** column shows your preview sentence in each family, downloaded or not. A family's sample is fetched only once you stop scrolling with it on screen, so flicking past a thousand families fetches nothing. It is a cut-down copy of the family holding just the letters of your sentence, a few kilobytes, kept in the "Google previews" folder and reused. Change the sentence and the samples for the rows on screen are fetched again once you stop typing. Until a sample arrives, and when you're offline, the row shows the sentence in the interface font. **Preferences › Fonts › Clear previews** deletes them all, and samples older than four months are deleted on their own.

Click the arrow beside a family (or press Right) to list its styles, each previewed in that style. Selecting a family or a style shows its details on the right: a large sample, the designers, its styles, variable axes, languages, popularity, and when Google added and last updated it. Use the toolbar above the list to download or activate the selection.

Downloading a family sends Google its name. A preview sends the family name and the letters of your preview sentence.

### Adobe Fonts

Fonts synced by Creative Cloud appear under **Adobe Fonts**, split into:

- **Active on this PC** — available to every Windows application.
- **Adobe apps only** — available inside Adobe applications.

WBFonts watches the sync folder and updates itself when you activate or deactivate fonts in Creative Cloud. It never copies, exports, collects or activates Adobe's files; their license keeps them inside Creative Cloud.

**Deactivate in Adobe Fonts…** (right-click, the state dot, or **Deactivate**) opens the family's page on fonts.adobe.com, where you deactivate it. Only Adobe can switch its fonts off, through your account. Creative Cloud then removes the font from this PC and WBFonts updates by itself. Each family opens once, and more than four families open your fonts list on fonts.adobe.com instead of a tab each.

### Windows fonts off and on

Right-click fonts under **Windows Fonts** and choose **Turn off in Windows…**.

- The file is not moved or deleted. WBFonts takes the font off Windows' list of installed fonts and remembers its entry, and puts that back exactly as it was when you turn the font on.
- Fonts Windows relies on (Segoe, Arial, Calibri and so on) are refused.
- Fonts installed for all users ask for an administrator.
- **Library › Turn all Windows fonts back on** undoes everything. It works with no library database open too.

### Find similar fonts

Select a font and choose **Find similar fonts**. The list becomes the 200 closest matches across every library, most alike first.

Each search gets a row under **Similar fonts** in the sidebar ("Like Minion Pro Semibold"), so you can come back to it after looking elsewhere. Finding fonts like one of the results adds another row and starts its list at the top. Searching for the same font again moves its row to the top. Typing in the search box narrows the matches, and the font they're compared with stays first. Searches clear 30 minutes after they're made; the one you're looking at waits until you leave it. Right-click a row (or press **Delete**) to remove it, or right-click the heading to clear them all. They aren't kept when WBFonts closes, and at most ten are kept at a time.

WBFonts studies each font's letterforms once and stores the result, in the background: a few seconds after fonts are added, and at start-up for any it hasn't studied yet (Windows and Adobe fonts too). So searches are normally instant. If you search while it's still studying a large library, the search waits for it and shows its progress.

### Glyph browser

**Show glyphs…** opens every character the font has, in Unicode order, with a jump list of the blocks it covers. Click a character for a large view, its code point, and buttons to copy the character or the code point.

### Relinking a library

**Library › Relink fonts to a folder…**, or right-click a library and choose **Relink to a folder…**. This is for pointing an imported library at your own copies of the fonts, rather than the copies in a Suitcase or Monotype vault.

1. Choose the folder that holds your fonts. WBFonts searches it and every subfolder.
2. It shows what it found before changing anything:
   - **Identical** — the same font data, whatever the file is called or wherever it sits.
   - **Same name, version, format and glyph count** but not byte-for-byte the same. These are offered separately; you choose whether to accept them.
   - **Already there** and **not found**.
3. Relinked fonts keep their libraries, sets, favorites, tags and notes. Active fonts are switched to the new file.

Fonts that are not found stay as they are, so you can run it again on another folder. Files that were only referenced, such as those in a Suitcase vault, are never touched. Copies in WBFonts' own font folder are deleted once the font points at your folder.

### Correcting fonts

Some fonts arrive with the wrong details: a family split in two ("Badhouse" and "Badhouse Light"), a style that should be called something else, the wrong weight, or an italic not marked italic. Select the fonts and choose **Correct details…** (right-click, the Edit menu, F2, or the button on a family's Info tab). You can change the family, style, weight, width, slope, foundry and classification. Where the selected fonts differ, a field starts empty and is left alone unless you fill it in.

The change is permanent: it is **written into the font file**, so every app and every computer sees it, not only WBFonts.

- **Names.** The family and style you enter become the font's own names. Older apps, which know only Regular, Italic, Bold and Bold Italic, show any other weight as a family of its own ("Badhouse Light"). A digital signature, which would no longer be valid, is removed.
- **The PostScript name stays the same** unless you tick **Also change the PostScript name**. Documents refer to fonts by it, so changing it makes apps ask to replace the font. WBFonts remembers every font's old names, so Activate fonts for document and the Adobe plug-ins still find it. The PostScript name of an OpenType PS (CFF) font is never changed, because its outlines carry the name too.
- **Files move to match.** A font in the font folder moves to its new family's folder. A font kept in place moves to a folder named after the new family when its folder was named after the old one, and is renamed when its file was named after the font. Untick **Move and rename the files to match** to leave them where they are.
- **Active fonts** are turned off, changed and turned back on. Close documents that use them first. Adobe apps may need restarting to show the new names.
- **Nothing is lost.** The first time a file is corrected, WBFonts keeps the original in the font folder's `Deleted\Originals of corrected fonts` folder. **Put back the original font…** restores it, byte for byte, under its original name and folder. The **Corrected fonts** smart set lists every corrected font, and a pencil after the name marks it.

**Move to family** (right-click) is the quick way to regroup fonts. Choose a family to merge the selection into it, **New family…** to split fonts out, or **Rename the … family…** to rename every style of a family in your libraries. When fonts move into a family their name starts with, the rest of the old name becomes their style ("Badhouse Light" into "Badhouse" makes it "Light").

Only fonts in your own libraries can be corrected. Windows, Adobe and Google fonts belong to their services, so WBFonts leaves them as they are; add a copy of a Google family to one of your libraries to correct it. PostScript Type 1 fonts need converting to OpenType first (**Clean up PostScript fonts…**), and a variable font's styles are named inside it, so only its family and foundry can be corrected. Check that each font's license lets you modify it.

**Classify as** on its own changes only WBFonts' classification and leaves the file alone. A classification you choose is kept by the font's content, so it survives the font being read again.

### Fonts for Adobe documents

**File › Activate fonts for document…** (or drop the file on the window) reads the fonts an InDesign, Illustrator, Photoshop, PDF or EPS file uses and activates the ones in your libraries before you open it, so the app shows no Missing Fonts dialog. A font in no library is looked for in the font folder too; the files found there are added to a set named **Auto Added** with the date and time, ready to sort into your own sets later (Preferences › Fonts turns this off). The Adobe plug-ins do the same.

**File › Install Adobe plug-ins…** installs the WBFonts plug-ins for Photoshop (2024 or later) and InDesign (2023 or later) through Creative Cloud. While WBFonts is running, they activate a document's missing fonts as it opens and update its text. Each adds a panel, **Plugins › WBFonts for Photoshop** (or InDesign), with a button to check the open document and a switch to stop checking on open. Fonts come only from your libraries and are activated Permanent, so the document still has them after a restart. If another program has a different copy of one of those fonts loaded (Monotype Connect did this with old Type 1 copies), the panel and WBFonts say so, since the app may use that copy instead. After you install or update WBFonts, it offers to install the plug-ins (or update them) when it finds Photoshop or InDesign. Illustrator has no plug-in; use Activate fonts for document.

### Importing from Monotype Connect

**File › Import from Monotype Connect…** finds the vault Monotype Connect, Extensis Connect Fonts or Suitcase Fusion uses and brings across its personal libraries, their sets, favorites and classifications. You choose whether to copy the fonts into the font folder or reference them where they are. The old app's vault is only read, never changed.

A font that Monotype listed in several libraries lands in the first one; its set memberships all come across.

### Collect for output

**File › Collect for output…** copies the selected fonts, or the whole list when nothing is selected, into a folder or a zip, grouped by family, with a text report listing every font, its PostScript name and version. Adobe fonts are listed in the report but not copied.

**File › Export selected font files…** copies just the files, without a report.

### Vault archives

**File › Create vault archive…** writes one `.wbfonts` file holding your libraries, sets, tags, favorites and notes, and the font files in the font folder, which WBFonts also calls the vault. Fonts left where they are can be included, so the archive is complete on its own.

**File › Restore from archive…** replaces your library database and its font folder with the archive's. What was there is moved into a `Backup-<date>` folder in the data folder, not deleted. WBFonts deactivates everything and restarts to finish; permanent fonts come back on. You can restore from the start window too, on a new computer for instance; the archive then becomes the default library database.

An archive's name ends in `.wbfonts`, as a library database's does. Open it with **Restore from archive…**, not **Open library database…**.

### Updates

WBFonts checks GitHub for a newer release shortly after it starts and every six hours while it runs. When there is one, an **Update available** button appears at the top of the window. **Help › Check for Updates…** asks straight away and links to the release notes.

Choosing to update downloads the installer while you keep working and checks that it arrived exactly as published. WBFonts then asks before closing; Windows asks for permission to install, and WBFonts opens again. Fonts you have activated stay active. If the install does not finish, WBFonts says so the next time it starts and offers the update again.

### Keyboard shortcuts

| Shortcut | Does |
|---|---|
| Ctrl+F | Search |
| Esc | Clear the search, or close a family page |
| Ctrl+A | Select every font shown |
| Ctrl+O | Activate temporarily, until you sign out |
| Ctrl+Shift+O | Activate permanently |
| Ctrl+K | Deactivate |
| Ctrl+Z | Undo |
| Delete | Remove from WBFonts (or, in a set, from the set); files are left alone |
| Shift+Delete | Delete font files (to the Deleted folder) |
| F2 | Correct details; in the sidebar, rename |
| Ctrl+I | Show or hide the details panel |
| Ctrl+, | Preferences |
| Ctrl+S | Save the library database |
| F5 | Re-read Windows and Adobe fonts |
| Right, Left | Open or close a family in Google Fonts |
| F1 | WBFonts Help |

**Alt** or **F10** goes to the menus.

Double-click a font or family to open its family page.

### Preferences

**Edit › Preferences…** (**Ctrl+,**) has three pages: **Appearance** (theme: System, Light or Dark, and accent), **Font folder** (where fonts are kept, and sharing with your other computers) and **Fonts** (start at sign-in, whether added fonts are copied into the font folder, and Google Fonts previews). **OK** saves your changes and **Cancel** leaves everything as it was. Moving the font folder, **Sync now** and **Clear previews** happen as soon as you choose them. Each library database has its own font folder.

## Questions and help

The [FAQ](docs/FAQ.md) answers the questions people ask most. Inside WBFonts, **Help › WBFonts Help** (**F1**) shows the FAQ and this guide, searchable and without needing the internet. **Help › Keyboard shortcuts** opens the list of shortcuts.

Found a bug, or missing something? **Help › Report a problem…** opens a new [issue](https://github.com/dgoldwas/WBFonts/issues) with your WBFonts and Windows versions filled in.

## Command line

`wbfonts-cli` does most of what the app does from a command window. Tick it in Setup to install it.

```
wbfonts-cli status                               counts and libraries
wbfonts-cli libraries                            libraries and their sets
wbfonts-cli new-library NAME
wbfonts-cli add PATH... [--library NAME] [--in-place]
wbfonts-cli list [TEXT] [--library NAME] [--active] [--limit N]
wbfonts-cli activate TEXT|--id 1,2|--library NAME [--permanent] [--replace]
wbfonts-cli deactivate TEXT|--id 1,2|--library NAME | --all
                                                 (Google fonts named are deleted; --all only switches them off)
wbfonts-cli remove TEXT|--id 1,2                 forget fonts (their files stay where they are)
wbfonts-cli restore                              turn permanent fonts back on after sign-in
wbfonts-cli refresh                              re-read Windows and Adobe fonts
wbfonts-cli adobe [TEXT]                         Adobe Fonts synced by Creative Cloud
wbfonts-cli google refresh | search TEXT | install FAMILY [--activate] [--permanent] | remove FAMILY
wbfonts-cli import-monotype [--vault PATH] [--copy]
wbfonts-cli relink FOLDER [--library NAME] [--loose] [--dry-run]
wbfonts-cli fix TEXT|--id 1,2 [--family X] [--style X] [--weight N] [--width 1-9] [--italic yes|no] [--foundry X] [--class X]
            [--ps-name] [--keep-place] [--keep-styles] [--yes]
                                                 correct fonts in their files (shows the plan without --yes)
wbfonts-cli unfix TEXT|--id 1,2                  put back the original files of corrected fonts
wbfonts-cli collect TEXT|--id 1,2|--library NAME --to FOLDER [--name NAME] [--zip]
wbfonts-cli archive create FILE [--include-in-place] | archive restore FILE
wbfonts-cli system-fonts list | off FILE... | on FILE... | restore-all
wbfonts-cli verify [db|folder] [--fix]           check the library against its files, or every file in the font folder
wbfonts-cli font-folder [PATH]                   show the font folder, or make PATH the font folder
wbfonts-cli share [on|off|sync|status]           share the library with your other computers through the font folder
wbfonts-cli convert-type1 FONT.pfb [OUT.otf]     write an OpenType copy of a PostScript Type 1 font
wbfonts-cli document-fonts FILE... [--activate]  list (and find or activate) the fonts an Adobe document uses
wbfonts-cli adobe-plugins [photoshop|indesign] [--out FOLDER] [--install]
                                                 build the Photoshop and InDesign plug-ins, and install them
wbfonts-cli check-update [--download]            ask GitHub for the latest release
wbfonts-cli info FILE...                         read a font file without adding it
```

Commands use the library database the app has open; `--catalog FILE` uses another one, and `--data FOLDER` uses `wbfonts.db` in that folder. In lists: `P` permanent, `T` temporary, `x` active through Windows or Adobe.

Finding similar fonts and the glyph browser need the app, since they draw the fonts.

## Where things live

| | |
|---|---|
| Program | `C:\Program Files\WarmButter\WBFonts` |
| Library database | `%LOCALAPPDATA%\WBFonts\wbfonts.db`, or any `.wbfonts` file you create |
| Font folder | Chosen in Preferences; by default `%LOCALAPPDATA%\WBFonts\Vault\`, or for a `.wbfonts` file "<name> Vault" beside it |
| Which database is open, and recent ones | `%LOCALAPPDATA%\WBFonts\catalogues.json` |
| Downloaded Google families | `%LOCALAPPDATA%\WBFonts\Google Fonts\`, or "<name> Google Fonts" beside a `.wbfonts` file. Earlier versions kept them in the font folder; they move the first time the database opens. |
| Search folder for fonts cache | `<searched folder>\.wbfonts\folder-search.cache`, with a local fallback under `%LOCALAPPDATA%\WBFonts\Folder search\` |
| Shared library state | `<font folder>\.wbfonts\`, one `.wbstate` file for each computer |
| Private copies of active fonts (shared libraries only) | `%LOCALAPPDATA%\WBFonts\Active fonts\` |
| Google Fonts previews | `%LOCALAPPDATA%\WBFonts\Google previews\` |
| Deleted fonts, retired PostScript fonts, originals of corrected fonts | `<font folder>\Deleted\`. Earlier versions kept originals in `Vault\.originals` and retired fonts in the data folder; they move here the first time the database opens. |
| Backups made by a restore | `%LOCALAPPDATA%\WBFonts\Backup-<date>\` |
| Windows fonts turned off | Registry: `SOFTWARE\WarmButter\WBFonts\Windows fonts turned off` (HKLM for all-users fonts, HKCU for yours) |
| Start at sign-in | Registry: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `WBFonts` |

Set the `WBFONTS_DATA` environment variable to use a different data folder.

## Building

Needs the .NET 8 SDK and, for the installer, Inno Setup 6.

```
dotnet test                              run the tests
dotnet run --project src/WBFonts.App     run the app from source

.\build-installer.ps1                    build artifacts\WBFonts-<version>-Setup.exe
.\build-installer.ps1 -Verify            install a per-user copy into a temp folder, start it, uninstall it
.\build-installer.ps1 -Install           build and install (asks for elevation)
.\build-installer.ps1 -Release           build and publish it as GitHub release v<version>
```

The version is the `Version` property in `src/WBFonts.App/WBFonts.App.csproj`, in the form `2026.11.27.2`. `-Release` takes its notes from that version's section of `CHANGELOG.md` and refuses to run with uncommitted changes.

| Folder | |
|---|---|
| `src/WBFonts.Core` | The engine: font parsing, catalog, activation, sources, relink, archives. No user interface. |
| `src/WBFonts.App` | The WPF application. |
| `src/WBFonts.Cli` | `wbfonts-cli`. |
| `tests/WBFonts.Tests` | xUnit tests for the engine, using small generated fonts and fakes for Windows. |
| `installer` | The Inno Setup script. |
| `tools` | `make-screenshots.ps1` renders the README screenshots in `docs/screenshots` from a demo library of Google Fonts; the windows are drawn off-screen, so it works with the screen locked. |

The icon is drawn by `src/WBFonts.App/assets/make-icon.ps1`, which mirrors `WBFonts-icon.svg`. The glass theme (`Theme.cs`, `WindowFrame.cs` and the styles in `App.xaml`) is shared with FrameGrabber.

## How it works

**Reading fonts.** `FontReader` parses the tables of TrueType and OpenType files and the header of Type 1 files itself; it never runs font programs. Each face gets a fingerprint: a hash of its table contents, leaving out the checksum adjustment and any digital signature, so a re-signed or renamed copy of the same font still matches. Duplicate detection and relinking rest on it.

**Activation.** Fonts are loaded for the current Windows session with `AddFontResourceEx` and removed with `RemoveFontResourceEx`, followed by a `WM_FONTCHANGE` broadcast so running applications notice. Nothing is written to Windows' list of installed fonts. A registry key marks "fonts were already restored in this session", so restarting WBFonts does not load anything twice. The key also records the boot time and the Windows logon session, so it only counts in the same sign-in: after a restart or a new sign-in, WBFonts turns Permanent fonts back on and marks Temporary ones as not active, since Windows has dropped them.

**Previews.** WPF draws ordinary font files directly from the file. Type 1 fonts and Adobe's extension-less files are drawn through GDI after loading the font privately into the WBFonts process only.

**Similarity.** For each font, eight telling letters are drawn, cropped to their ink, and reduced to a small coverage grid plus their proportions. Two fonts are compared by how much those grids differ. It sees weight, contrast, serifs and letter structure; it does not read font metadata.

**Adobe Fonts.** Read from Creative Cloud's sync folder (`%APPDATA%\Adobe\CoreSync\plugins\livetype`) and its manifest. Read-only by design.

**Sharing between computers.** Each computer keeps its own database. What they share is a list of facts, each with a time stamp: this font (by fingerprint) is in that library, is a favorite, is in that set. Every computer writes all the facts it knows to its own file in `<font folder>\.wbfonts\` and never touches another computer's file, so computers write to different state files. On reading another computer's file the newest stamp wins, fact by fact, and the database is brought into line. A removal is a fact too, which is how WBFonts tells "removed on purpose" from "the file hasn't arrived" or "the file went missing". Merging never moves or deletes a font file.

**Updates.** The releases are public, so no sign-in is needed. If the `WBFONTS_GITHUB_TOKEN`, `GH_TOKEN` or `GITHUB_TOKEN` environment variable is set, or the GitHub CLI is signed in (`gh auth login`), WBFonts sends that sign-in along, which GitHub allows more checks an hour for; one GitHub turns down is dropped and the check made without it. The installer is checked against the SHA-256 GitHub publishes.

**Fonts for documents.** See [docs/auto-activation.md](docs/auto-activation.md).

**Google Fonts.** The catalog and each family's download manifest come from `fonts.google.com`; files are fetched only from `fonts.gstatic.com`, over HTTPS, into a folder named by WBFonts rather than by the manifest.

## Limits and things not built yet

- **Not built:** an Illustrator plug-in, and activating a set when a particular application starts.
- **The Adobe plug-ins act after a document opens,** so Photoshop or InDesign may show its Missing Fonts dialog first. Activate fonts for document avoids that.
- **A font belongs to one library.** Use sets to group fonts across a library.
- **Sharing between computers is as current as your sync program.** WBFonts can't make it run. A Windows, Adobe or Google font placed in a shared set shows on another PC only where that PC has the same font file. Two sets given the same name on two PCs before they first sync stay two sets.
- **Fonts Suitcase turned off in Windows** are recorded in Suitcase's own list. WBFonts does not read it, so it will not show or restore them.
- **The protected Windows fonts** are a built-in list that errs on the side of caution, so it may refuse a font you could safely turn off.
- **Classifications are a first guess** from the font's names and flags, not from its shapes; change them per font with Classify as or Correct details.
- **Correcting a font replaces its localised names** (a family name in Japanese, say) with the one you enter, and keeps only English for the names it changes.
- **Similar fonts** compares Latin letters, so symbol fonts and fonts without them are left out.
- **Windows only.**

## License

WBFonts is made by [Warm Butter Design](https://warmbutter.com) and released under the [MIT License](LICENSE): use it, change it and share it freely, keeping the copyright notice. It comes with no warranty.

The demo fonts in the screenshots are from Google Fonts, under the SIL Open Font License. Fonts you manage with WBFonts keep their own licenses; check that yours allow what you do with them, such as correcting or collecting them.
