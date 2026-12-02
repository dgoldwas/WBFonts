using WBFonts.Core;
using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Import;
using WBFonts.Core.Library;

// wbfonts-cli — command-line front end to the WBFonts engine.
Console.OutputEncoding = System.Text.Encoding.UTF8;
var argList = args.ToList();
string? Option(string name)
{
    int i = argList.IndexOf(name);
    if (i < 0 || i + 1 >= argList.Count) return null;
    string value = argList[i + 1];
    argList.RemoveRange(i, 2);
    return value;
}
bool Flag(string name) => argList.Remove(name);

string? dataFolder = Option("--data");
if (argList.Count == 0 || argList[0] is "help" or "--help" or "-h") { PrintHelp(); return 0; }
string command = argList[0];
argList.RemoveAt(0);

try
{
    if (command == "check-update")
    {
        bool download = Flag("--download");
        var latest = await WBFonts.Core.Updates.UpdateService.CheckLatestAsync(CancellationToken.None);
        if (latest is null) { Console.WriteLine("No published release with an installer was found."); return 2; }
        Console.WriteLine($"Latest release: {latest.Title} ({latest.AssetName}, {latest.Size / 1048576.0:F1} MB)");
        Console.WriteLine($"This copy is {WBFonts.Core.Updates.UpdateService.CurrentVersion}: " +
                          (WBFonts.Core.Updates.UpdateService.IsNewer(latest.Version, WBFonts.Core.Updates.UpdateService.CurrentVersion) ? "an update is available." : "up to date."));
        if (download)
        {
            string path = await WBFonts.Core.Updates.UpdateService.DownloadAsync(latest, null, CancellationToken.None);
            Console.WriteLine($"Downloaded and verified {path} (SHA-256 {(latest.Sha256 is null ? "not published by GitHub" : "matches")}).");
        }
        return 0;
    }

    if (command == "info")
    {
        foreach (string path in argList)
            foreach (var f in FontReader.ReadFile(path))
                Console.WriteLine($"{f.FullName}\n  PostScript name: {f.PostScriptName}\n  Family / style:  {f.Family} / {f.Style}\n" +
                                  $"  Version:         {f.Version}\n  Foundry:         {f.Foundry}\n  Format:          {f.FormatLabel}{(f.IsVariable ? " (variable)" : "")}\n" +
                                  $"  Glyphs:          {f.GlyphCount}\n  Weight / width:  {f.Weight} / {f.Width}\n  Fingerprint:     {f.Fingerprint}");
        return 0;
    }

    if (command == "document-fonts" && argList.Count > 0 && dataFolder is null && !argList.Contains("--activate"))
    {
        // With no library database named, only read the document (no catalogue is opened).
        foreach (string path in argList)
        {
            var fonts = DocumentFonts.Read(path);
            Console.WriteLine($"{path}: {fonts.Count} font(s)");
            foreach (var f in fonts) Console.WriteLine($"  {f.Display}" + (f.PostScriptName is not null && f.Family is not null ? $"  ({f.Family} / {f.Style})" : ""));
        }
        return 0;
    }

    if (command == "adobe-plugins")
    {
        // adobe-plugins [photoshop|indesign] [--out FOLDER] [--install]: builds the .ccx packages (and installs them).
        string output = Option("--out") ?? Path.Combine(dataFolder ?? Engine.DefaultDataFolder, "Adobe plug-ins");
        bool install = Flag("--install");
        var hosts = argList.Count == 0
            ? Enum.GetValues<WBFonts.Core.Bridge.AdobeHost>()
            : argList.Select(a => Enum.TryParse<WBFonts.Core.Bridge.AdobeHost>(a, true, out var h) ? h
                                  : throw new ArgumentException($"Unknown app \"{a}\"; use photoshop or indesign.")).ToArray();
        int failed = 0;
        foreach (var host in hosts)
        {
            if (!install)
            {
                Console.WriteLine(WBFonts.Core.Bridge.AdobePlugins.BuildPackage(host, output, dataFolder ?? Engine.DefaultDataFolder));
                Console.WriteLine($"  {WBFonts.Core.Bridge.AdobePlugins.DisplayName(host)} " +
                                  (WBFonts.Core.Bridge.AdobePlugins.HostInstalled(host) ? "is installed" : "(a supported version) isn't installed") +
                                  $"; plug-in {WBFonts.Core.Bridge.AdobePlugins.InstalledVersion(host) ?? "not installed"}" +
                                  $" (this package is {WBFonts.Core.Bridge.AdobePlugins.Manifest(host).Version})");
                continue;
            }
            var result = await WBFonts.Core.Bridge.AdobePlugins.InstallAsync(host, output, dataFolder ?? Engine.DefaultDataFolder);
            Console.WriteLine(result.Package);
            Console.WriteLine($"  {(result.Ok ? "" : "! ")}{result.Message}");
            if (!result.Ok) failed++;
        }
        return failed == 0 ? 0 : 2;
    }

    if (command == "convert-type1")
    {
        // convert-type1 FONT.pfb [OUT.otf]: writes an OpenType (CFF) copy; the Type 1 files are not touched.
        if (argList.Count == 0) { Console.Error.WriteLine("Usage: wbfonts-cli convert-type1 FONT.pfb [OUT.otf]"); return 2; }
        string source = argList[0];
        var result = Type1Converter.Convert(source);
        string output = argList.Count > 1 ? argList[1] : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!, result.PostScriptName + ".otf");
        File.WriteAllBytes(output, result.Data);
        Console.WriteLine($"{output}: {result.Family} {result.Style} ({result.PostScriptName}), {result.GlyphCount} glyphs, {result.KerningPairs} kerning pairs");
        return 0;
    }

    if (command == "archive" && argList.Count >= 2 && argList[0] == "restore")
    {
        var restored = ArchiveService.Restore(argList[1], dataFolder ?? Engine.DefaultDataFolder);
        Console.WriteLine($"Restored {restored.Faces} fonts. {restored.MissingFiles} font file(s) are missing." +
                          (restored.BackupFolder is null ? "" : $" The previous catalog and vault were moved to {restored.BackupFolder}."));
        return 0;
    }

    // Without --data or --catalog, use the library database the desktop app has open.
    string? cataloguePath = Option("--catalog") ?? Option("--catalogue"); // --catalogue still accepted
    if (cataloguePath is null && dataFolder is null)
        cataloguePath = CatalogueRegistry.Current ?? throw new ArgumentException("No library database is open. Open one in WBFonts, or name one with --catalog FILE.");
    using var engine = new Engine(dataFolder, cataloguePath: cataloguePath);
    var db = engine.Database;

    Library FindLibrary(string? name)
    {
        if (name is null) return engine.EnsureDefaultLibrary();
        return db.GetLibraries().FirstOrDefault(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
               ?? throw new ArgumentException($"There is no library called \"{name}\".");
    }

    List<FaceRow> Select()
    {
        string? ids = Option("--id");
        string? libraryName = Option("--library");
        if (ids is not null)
            return db.GetFacesByIds(ids.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToList()).ToList();
        string text = string.Join(' ', argList);
        if (text.Length == 0 && libraryName is null) throw new ArgumentException("Say which fonts: a search text, --library NAME or --id 1,2,3.");
        return db.GetFaces(new FaceQuery { Text = text, LibraryId = libraryName is null ? null : FindLibrary(libraryName).Id, ManagedOnly = true }).ToList();
    }

    int Report(ActivationResult result, string verb)
    {
        Console.WriteLine($"{verb} {result.FilesChanged} font file(s).");
        foreach (var issue in result.Issues) Console.WriteLine("  ! " + issue.Describe());
        return result.Issues.Count == 0 ? 0 : 2;
    }

    switch (command)
    {
        case "document-fonts":
        {
            // document-fonts FILE [--activate]: which of a document's fonts are in WBFonts, and (with --activate) activate them.
            bool activate = Flag("--activate");
            foreach (string path in argList)
            {
                var fonts = DocumentFonts.Read(path);
                var result = activate ? engine.Finder.ActivateFor(fonts) : new DocumentActivation(engine.Finder.Find(fonts), 0, Array.Empty<string>());
                Console.WriteLine($"{path}: {fonts.Count} font(s); {result.Count(FindStatus.Available)} available, {result.Count(FindStatus.Found)} found in libraries, " +
                                  $"{result.Count(FindStatus.NotFound)} not found" + (activate ? $"; activated {result.Activated} file(s)" : ""));
                foreach (var m in result.Matches)
                    Console.WriteLine($"  {m.Status,-18} {m.Wanted.Display}" + (m.Face is null ? "" : $"  -> {m.Face.FullName} [{m.Face.Storage}, by {m.How}]{(m.IsType1 ? " (Type 1)" : "")}"));
                foreach (string p in result.Problems) Console.WriteLine("  ! " + p);
                if (result.AddedFromFontFolder is { } added)
                    Console.WriteLine($"  Added {added.Files.Count} file(s) from the font folder to the set \"{added.SetName}\".");
            }
            return 0;
        }

        case "status":
        {
            var c = db.GetCounts();
            Console.WriteLine($"Library database: {engine.CataloguePath}");
            Console.WriteLine($"Font folder: {engine.VaultFolder}");
            Console.WriteLine($"Managed fonts: {c.Faces} faces in {c.Families} families ({c.Files} files), {c.Active} active");
            foreach (var l in db.GetLibraries()) Console.WriteLine($"  {l.Kind,-7} {l.Name}: {l.FaceCount} faces");
            return 0;
        }
        case "libraries":
            foreach (var l in db.GetLibraries())
            {
                Console.WriteLine($"{l.Name} [{l.Kind}] — {l.FaceCount} faces");
                foreach (var s in db.GetSets(l.Id)) Console.WriteLine($"    set: {s.Name} ({s.FaceCount})");
            }
            return 0;
        case "new-library":
            Console.WriteLine($"Created library \"{db.CreateLibrary(string.Join(' ', argList)).Name}\".");
            return 0;
        case "add":
        {
            bool inPlace = Flag("--in-place");
            var library = FindLibrary(Option("--library"));
            var result = engine.Library.Import(library.Id, argList, copyToVault: !inPlace);
            Console.WriteLine($"Added {result.FacesAdded} faces from {result.FilesAdded} files to \"{library.Name}\"; {result.AlreadyPresent} already present; {result.Skipped.Count} skipped.");
            foreach (var (path, reason) in result.Skipped.Take(20)) Console.WriteLine($"  skipped {path}: {reason}");
            return 0;
        }
        case "list":
        {
            bool activeOnly = Flag("--active");
            int limit = int.Parse(Option("--limit") ?? "50");
            string? libraryName = Option("--library");
            var faces = db.GetFaces(new FaceQuery
            {
                Text = string.Join(' ', argList), Active = activeOnly ? true : null,
                LibraryId = libraryName is null ? null : FindLibrary(libraryName).Id,
            });
            foreach (var f in faces.Take(limit))
                Console.WriteLine($"{f.Id,6}  {Mark(f)}  {f.DisplayName,-44} {f.PostScriptName,-36} {f.Storage}{(f.ExternalState.Length > 0 ? " · " + f.ExternalState : "")}");
            Console.WriteLine($"{faces.Count} face(s){(faces.Count > limit ? $", showing {limit}" : "")}.");
            return 0;
        }
        case "activate":
        {
            bool permanent = Flag("--permanent"), replace = Flag("--replace");
            var faces = Select();
            return Report(engine.Activation.Activate(faces.Select(f => f.Id).ToList(),
                permanent ? ActivationMode.Permanent : ActivationMode.Temporary, replace), "Activated");
        }
        case "deactivate":
        {
            if (Flag("--all")) return Report(engine.Activation.DeactivateAll(), "Deactivated");
            var (result, google) = engine.Deactivate(Select().Select(f => f.Id).ToList());
            if (google > 0) Console.WriteLine($"Deleted {google} downloaded Google Fonts file(s); download them again with: google install FAMILY");
            return Report(result, "Deactivated");
        }
        case "remove":
            Console.WriteLine($"Removed {engine.Library.Remove(Select().Select(f => f.Id).ToList())} font file(s).");
            return 0;
        case "restore":
            return Report(engine.Activation.RestoreSession(), "Restored");
        case "refresh":
        {
            var (system, adobe) = engine.RefreshExternalSources();
            Console.WriteLine($"Windows fonts: {system.Total} files ({system.Added} new, {system.Removed} gone, {system.Unreadable} unreadable)");
            Console.WriteLine(engine.AdobeFonts.IsAvailable
                ? $"Adobe fonts:   {adobe.Total} files ({adobe.Added} new, {adobe.Removed} gone, {adobe.Unreadable} unreadable)"
                : "Adobe fonts:   Creative Cloud font sync was not found on this computer.");
            return 0;
        }
        case "adobe":
        {
            int limit = int.Parse(Option("--limit") ?? "25");
            engine.AdobeFonts.Refresh();
            var faces = db.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Adobe, Text = string.Join(' ', argList) });
            foreach (var g in faces.GroupBy(f => f.ExternalState))
                Console.WriteLine($"{g.Key}: {g.Count()} faces in {g.Select(f => f.Family).Distinct().Count()} families");
            foreach (var f in faces.Where(f => f.IsActive).Take(limit))
                Console.WriteLine($"  {f.DisplayName,-44} {f.PostScriptName}");
            return 0;
        }
        case "google":
        {
            string sub = argList.Count > 0 ? argList[0] : "";
            if (argList.Count > 0) argList.RemoveAt(0);
            string name = string.Join(' ', argList.Where(a => !a.StartsWith("--")));
            switch (sub)
            {
                case "refresh":
                    Console.WriteLine($"Google Fonts catalog: {await engine.GoogleFonts.RefreshCatalogueAsync()} families.");
                    return 0;
                case "search":
                    if (db.GoogleCatalogueCount() == 0) await engine.GoogleFonts.RefreshCatalogueAsync();
                    foreach (var g in db.GetGoogleCatalogue(name).Take(30))
                        Console.WriteLine($"{(g.Installed ? "*" : " ")} {g.Family,-36} {g.Category,-12} {g.StyleCount,3} styles{(g.IsVariable ? " (variable)" : "")}");
                    return 0;
                case "install":
                {
                    bool activate = Flag("--activate"), permanent = Flag("--permanent");
                    name = string.Join(' ', argList.Where(a => !a.StartsWith("--")));
                    var result = await engine.GoogleFonts.InstallFamilyAsync(name);
                    Console.WriteLine($"{name}: added {result.FacesAdded} faces ({result.AlreadyPresent} already present, {result.Skipped.Count} skipped).");
                    if (!activate) return 0;
                    var ids = db.GetFaceIdsBySource(db.GetOrCreateServiceLibrary(LibraryKind.Google, "Google Fonts").Id, name);
                    return Report(engine.Activation.Activate(ids, permanent ? ActivationMode.Permanent : ActivationMode.Temporary), "Activated");
                }
                case "remove":
                    Console.WriteLine($"Removed {engine.GoogleFonts.UninstallFamily(name)} font file(s) of {name}.");
                    return 0;
                default:
                    throw new ArgumentException("Use: google refresh | search TEXT | install FAMILY [--activate] | remove FAMILY");
            }
        }
        case "import-monotype":
        {
            bool copy = Flag("--copy");
            string vault = Option("--vault") ?? MonotypeVaultImporter.FindVault() ?? throw new ArgumentException("No Monotype vault was found; pass --vault PATH.");
            var progress = new Progress<ImportProgress>(p => { if (p.Done % 1000 == 0 && p.Done > 0) Console.WriteLine($"  {p.Done}/{p.Total}"); });
            var r = engine.MonotypeImporter.Import(vault, copy, progress);
            Console.WriteLine($"Imported {r.Faces} faces from {r.Files} files into {r.Libraries} libraries, {r.Sets} sets, {r.Favorites} favorites. " +
                              $"{r.MissingFiles} files missing, {r.Unreadable} unreadable.");
            return 0;
        }
        case "fix":
        {
            // fix SEARCH|--id 1,2 [--family X] [--style X] [--weight N] [--width N] [--italic yes|no] [--foundry X] [--class X]
            //     [--ps-name] [--keep-place] [--keep-styles] [--yes]: correct fonts, writing the change into the font files.
            string? family = Option("--family"), style = Option("--style"), weight = Option("--weight"), width = Option("--width"),
                italic = Option("--italic"), foundry = Option("--foundry"), cls = Option("--class");
            bool psName = Flag("--ps-name"), keepPlace = Flag("--keep-place"), keepStyles = Flag("--keep-styles"), yes = Flag("--yes");
            var edit = new FontEdit
            {
                Family = family, Style = style, Weight = weight is null ? null : int.Parse(weight), Width = width is null ? null : int.Parse(width),
                Italic = italic is null ? null : italic.Equals("yes", StringComparison.OrdinalIgnoreCase), Foundry = foundry, Classification = cls,
                ChangePostScriptName = psName,
            };
            var plan = engine.Fixes.Plan(Select().Select(f => f.Id).ToList(), edit, new FixOptions { MoveFiles = !keepPlace, StylesFromOldFamily = !keepStyles });
            foreach (var file in plan.Files)
                foreach (var fix in file.Fixes)
                    Console.WriteLine($"  {fix.Face.Family} / {fix.Face.Style} ({fix.Face.PostScriptName}) -> {fix.Names.TypoFamily} / {fix.Names.TypoStyle} ({fix.Names.PostScriptName})");
            foreach (var (face, reason) in plan.Refused) Console.WriteLine($"  not changed: {face.DisplayName}: {reason}");
            foreach (string w in plan.Warnings) Console.WriteLine("  note: " + w);
            if (!yes) { Console.WriteLine($"{plan.Fonts} font(s) in {plan.Files.Count} file(s) would change. Add --yes to change the files."); return 0; }
            var result = engine.Fixes.Run(plan);
            Console.WriteLine($"Corrected {result.Corrected} font(s).");
            foreach (var (font, reason) in result.Failed) Console.WriteLine($"  failed {font}: {reason}");
            return result.Failed.Count == 0 ? 0 : 2;
        }

        case "unfix":
        {
            // unfix SEARCH|--id 1,2: put back the original files of corrected fonts.
            var result = engine.Fixes.RestoreOriginals(Select().Where(f => f.Corrected).Select(f => f.Id).ToList());
            Console.WriteLine($"Put back {result.Corrected} original font file(s).");
            foreach (var (font, reason) in result.Failed) Console.WriteLine($"  failed {font}: {reason}");
            return result.Failed.Count == 0 ? 0 : 2;
        }

        case "relink":
        {
            bool loose = Flag("--loose"), dryRun = Flag("--dry-run");
            string? libraryName = Option("--library");
            if (argList.Count == 0) throw new ArgumentException("Use: relink FOLDER [--library NAME] [--loose] [--dry-run]");
            var faces = db.GetFaces(new FaceQuery { LibraryId = libraryName is null ? null : FindLibrary(libraryName).Id, ManagedOnly = true });
            var plan = engine.Relink.Plan(faces, argList[0]);
            Console.WriteLine($"Scanned {plan.FilesScanned} font files in {plan.Folder}.");
            Console.WriteLine($"  {plan.Exact.Count} fonts found (identical), {plan.SameNameAndVersion.Count} found with the same name and version but different data,");
            Console.WriteLine($"  {plan.AlreadyThere} already point there, {plan.NotFound.Count} not found.");
            if (dryRun) return 0;
            var result = engine.Relink.Apply(plan, loose);
            Console.WriteLine($"Relinked {result.Relinked} font file(s); deleted {result.VaultCopiesDeleted} vault copies; skipped {result.Skipped.Count}.");
            foreach (var (name, reason) in result.Skipped.Take(20)) Console.WriteLine($"  skipped {name}: {reason}");
            return 0;
        }
        case "collect":
        {
            bool zip = Flag("--zip");
            string to = Option("--to") ?? throw new ArgumentException("Use: collect TEXT|--id 1,2|--library NAME --to FOLDER [--name NAME] [--zip]");
            string name = Option("--name") ?? "Fonts";
            var r = engine.Library.Collect(Select().Select(f => f.Id).ToList(), to, name, zip);
            Console.WriteLine($"Collected {r.FontsListed} fonts ({r.FilesCopied} files) into {r.Location}. {r.AdobeLeftOut} Adobe fonts left out, {r.Missing} missing.");
            return 0;
        }
        case "archive":
        {
            bool includeInPlace = Flag("--include-in-place");
            if (argList.Count < 2 || argList[0] != "create") throw new ArgumentException("Use: archive create FILE [--include-in-place] | archive restore FILE");
            var r = ArchiveService.Create(db, engine.VaultFolder, Path.GetFullPath(argList[1]), includeInPlace);
            Console.WriteLine($"Archived the catalog and {r.FontFiles} files to {r.Path} ({r.Bytes / 1048576.0:F1} MB).");
            return 0;
        }
        case "system-fonts":
        {
            string sub = argList.Count > 0 ? argList[0] : "list";
            var files = argList.Skip(1).Select(Path.GetFullPath).ToList();
            var r = sub switch
            {
                "off" => engine.SystemSwitch.TurnOff(files),
                "on" => engine.SystemSwitch.TurnOn(files),
                "restore-all" => engine.SystemSwitch.TurnOnAll(),
                "list" => null,
                _ => throw new ArgumentException("Use: system-fonts list | off FILE... | on FILE... | restore-all"),
            };
            engine.SystemFonts.Refresh();
            if (r is null)
            {
                foreach (var (path, machine) in engine.SystemSwitch.TurnedOff()) Console.WriteLine($"{(machine ? "all users" : "this user"),-10} {path}");
                Console.WriteLine($"{engine.SystemSwitch.TurnedOff().Count} Windows font(s) turned off.");
                return 0;
            }
            Console.WriteLine($"Changed {r.Changed} font file(s).");
            foreach (string f in r.Protected) Console.WriteLine($"  ! {Path.GetFileName(f)} is one Windows relies on and stays on.");
            foreach (string f in r.NeedElevation) Console.WriteLine($"  ! {Path.GetFileName(f)} is installed for all users; run this from an administrator prompt.");
            foreach (string f in r.NotFound) Console.WriteLine($"  ! {Path.GetFileName(f)} is not in the list to change.");
            return r.NeedElevation.Count + r.NotFound.Count == 0 ? 0 : 2;
        }
        case "verify":
        {
            // verify [db|folder] [--fix]: checks the catalogue against its files, or every file in the font folder.
            bool fix = Flag("--fix");
            string what = argList.Count > 0 ? argList[0] : "db";
            var report = what == "folder" ? engine.Verify.VerifyFontFolder() : engine.Verify.VerifyDatabase();
            Console.WriteLine($"{report.Title}: {report.Checked:N0} checked in {report.Took.TotalSeconds:N1}s; {report.Errors:N0} error(s), {report.Warnings:N0} warning(s), {report.Issues.Count:N0} issue(s) in all.");
            foreach (var i in report.Issues)
            {
                Console.WriteLine($"  {i.Severity,-7} {i.Problem,-17} {i.Font} | {i.Path}");
                Console.WriteLine($"          {i.Detail}");
            }
            if (fix)
            {
                var (done, failed) = engine.Verify.Fix(report.Issues);
                Console.WriteLine($"Fixed {done:N0}.");
                foreach (var (issue, reason) in failed) Console.WriteLine($"  ! {issue.Path}: {reason}");
                var add = report.Issues.Where(i => i.Problem == VerifyProblem.NotInLibrary).Select(i => i.Path).ToList();
                if (add.Count > 0) Console.WriteLine($"Added {engine.Library.Import(engine.EnsureDefaultLibrary().Id, add, copyToVault: true).FacesAdded:N0} font(s) to the library.");
            }
            return report.Errors > 0 ? 2 : 0;
        }
        case "font-folder":
        {
            // font-folder [PATH]: shows the font folder, or makes PATH the font folder (what is in the current one moves there).
            if (argList.Count > 0) Console.WriteLine($"{engine.MoveFontFolder(argList[0])} file(s) moved.");
            Console.WriteLine($"Font folder: {engine.VaultFolder}");
            return 0;
        }
        case "share":
        {
            // share [on|off|sync|status]: sharing this library with other computers through the font folder.
            string action = argList.Count > 0 ? argList[0] : "status";
            var sharing = engine.Sharing;
            if (action is "on" or "off") engine.SetSharing(action == "on");
            else if (action is not ("sync" or "status")) throw new ArgumentException("Use: share on | off | sync | status");
            Console.WriteLine($"Font folder: {engine.VaultFolder}");
            Console.WriteLine(sharing.Enabled ? $"This library is shared as {sharing.DeviceName}." : "This library isn't shared.");
            if (sharing.Enabled && action != "status")
            {
                int shown = 0;
                var report = sharing.Sync(true, new ConsoleProgress(p =>
                {
                    if (p.CurrentFile.Length > 0 && ++shown % 500 == 0) Console.WriteLine($"  … {p.Done:N0}{(p.Total > 0 ? $" of {p.Total:N0}" : "")}");
                }));
                Console.WriteLine(report.Describe());
                if (report.Recorded > 0) Console.WriteLine($"{report.Recorded:N0} change(s) made here were written for the other computers.");
            }
            foreach (var p in sharing.Enabled ? sharing.Peers : sharing.ComputersIn(engine.VaultFolder))
                Console.WriteLine($"  {p.Name}: {p.Fonts:N0} fonts, {p.Sets:N0} sets, last heard {p.Written.ToLocalTime():g}, WBFonts {p.AppVersion}" + (p.Problem is null ? "" : " — " + p.Problem));
            if (sharing.Enabled && sharing.NewFiles.Count > 0)
            {
                Console.WriteLine($"{sharing.NewFiles.Count:N0} font file(s) in the font folder aren't in a library:");
                foreach (string f in sharing.NewFiles.Take(20)) Console.WriteLine("  " + Path.GetRelativePath(engine.VaultFolder, f));
                if (sharing.NewFiles.Count > 20) Console.WriteLine("  …");
            }
            return 0;
        }
        default:
            Console.Error.WriteLine($"Unknown command \"{command}\".");
            PrintHelp();
            return 1;
    }
}
catch (Exception ex) when (ex is ArgumentException or FontParseException or IOException or InvalidDataException
                           or System.Net.Http.HttpRequestException or FormatException or TaskCanceledException)
{
    Console.Error.WriteLine("wbfonts-cli: " + ex.Message);
    return 1;
}

static string Mark(FaceRow f) => f.Activation switch
{
    ActivationMode.Permanent => "P",
    ActivationMode.Temporary => "T",
    ActivationMode.External => "x",
    _ => f.Missing ? "?" : ".",
};

static void PrintHelp() => Console.WriteLine("""
    wbfonts-cli — WBFonts from the command line

      status                               counts and libraries
      libraries                            libraries and their sets
      new-library NAME
      add PATH... [--library NAME] [--in-place]
      list [TEXT] [--library NAME] [--active] [--limit N]
      activate TEXT|--id 1,2|--library NAME [--permanent] [--replace]
      deactivate TEXT|--id 1,2|--library NAME | --all
      remove TEXT|--id 1,2                 forget fonts (their files stay where they are)
      restore                              re-apply permanent activations after sign-in
      refresh                              re-read Windows and Adobe fonts
      adobe [TEXT]                         Adobe Fonts synced by Creative Cloud
      google refresh | search TEXT | install FAMILY [--activate] [--permanent] | remove FAMILY
      import-monotype [--vault PATH] [--copy]
      relink FOLDER [--library NAME] [--loose] [--dry-run]
                                           point cataloged fonts at copies found under FOLDER
      fix TEXT|--id 1,2 [--family X] [--style X] [--weight N] [--width 1-9] [--italic yes|no] [--foundry X] [--class X]
          [--ps-name] [--keep-place] [--keep-styles] [--yes]
                                           correct fonts: rewrite the font files and move them to match
      unfix TEXT|--id 1,2                  put back the original files of corrected fonts
      collect TEXT|--id 1,2|--library NAME --to FOLDER [--name NAME] [--zip]
      archive create FILE [--include-in-place] | archive restore FILE
      system-fonts list | off FILE... | on FILE... | restore-all
      verify [db|folder] [--fix]           check the library against its files, or every file in the font folder
      font-folder [PATH]                   show the font folder, or make PATH the font folder
      share [on|off|sync|status]           share this library with your other computers through the font folder
      convert-type1 FONT.pfb [OUT.otf]     write an OpenType (CFF) copy of a PostScript Type 1 font
      document-fonts FILE... [--activate]  list the fonts an InDesign, Illustrator, Photoshop, PDF or EPS file uses, and find (or activate) them
      adobe-plugins [photoshop|indesign] [--out FOLDER] [--install]
                                           build the Photoshop and InDesign plug-ins (.ccx), and install them with Creative Cloud
      check-update [--download]            ask GitHub for the latest release
      info FILE...                         read a font file without adding it

    Commands use the library database WBFonts has open. --catalog FILE uses another one; --data FOLDER uses wbfonts.db in that folder. In lists: P permanent, T temporary, x active through Windows or Adobe.
    """);

/// <summary>Reports progress straight to the console, on whichever thread the work runs.</summary>
internal sealed class ConsoleProgress(Action<ImportProgress> report) : IProgress<ImportProgress>
{
    public void Report(ImportProgress value) => report(value);
}
