using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WBFonts.App;
using WBFonts.Core;
using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Sources;

namespace WBFonts.Screenshots;

/// <summary>
/// Builds a demo library of free Google Fonts and renders the README screenshots from the real WBFonts windows.
/// The windows are drawn with RenderTargetBitmap, so this works with the screen locked and never takes the desktop.
///
///   Screenshots build-demo DATAFOLDER       download the demo fonts and make the libraries, sets, favourites and tags
///   Screenshots shoot DATAFOLDER OUTFOLDER  render the screenshots
///   Screenshots folder-search DATAFOLDER OUTFOLDER SCANFOLDER  try Tools › Search folder for fonts on a folder
///   Screenshots correct-dialog DATAFOLDER OUTFOLDER  render the Correct details dialog
///   Screenshots google-previews DATAFOLDER OUTFOLDER  try the Google Fonts previews and the scroll bar
///   Screenshots duplicates DATAFOLDER OUTFOLDER  Duplicates, with a second copy of one family in another library
///   Screenshots settings DATAFOLDER OUTFOLDER  Preferences on each of its tabs
///   Screenshots ui DATAFOLDER OUTFOLDER  the shared UI standard: Preferences, the main window, dialogs and toasts, isolated
///
/// Add --isolated to build-demo to keep it, like ui, away from this PC's own fonts: nothing is activated or registered with
/// Windows, and Windows Fonts and Adobe Fonts are not read.
///   Screenshots verify DATAFOLDER OUTFOLDER  Verify database and Verify font folder, as found
///   Screenshots nav-state DATAFOLDER OUTFOLDER  folds sidebar rows, refreshes and reopens, and says what stayed folded
///   Screenshots undo DATAFOLDER OUTFOLDER  Del, Shift+Del and Ctrl+Z on a few fonts (use a copy of the demo: it changes the library)
///   Screenshots help DATAFOLDER OUTFOLDER  Help (F1) on a few topics, light and dark, and a search
///   Screenshots help-menu DATAFOLDER OUTFOLDER  the Help menu, Help, a search, About and the start window, light and dark, isolated
///   Screenshots similar DATAFOLDER OUTFOLDER  Find similar twice, its sidebar rows, the scroll reset and the 30-minute clearing
/// </summary>
public static class Program
{
    const double Scale = 1.5; // 144 dpi, as on a 150% display

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("Screenshots build-demo DATAFOLDER | shoot DATAFOLDER OUTFOLDER"); return 2; }
        string data = Path.GetFullPath(args[1]);
        Environment.SetEnvironmentVariable("WBFONTS_DATA", data);
        if (args[0] == "build-demo") return BuildDemo(data, args.Contains("--isolated")).GetAwaiter().GetResult();
        bool folderSearch = args[0] == "folder-search" && args.Length >= 4;
        bool correct = args[0] == "correct-dialog", google = args[0] == "google-previews", duplicates = args[0] == "duplicates", similar = args[0] == "similar";
        bool specimens = args[0] == "specimens";
        bool sharing = args[0] == "sharing", settingsTabs = args[0] == "settings", undo = args[0] == "undo", verify = args[0] == "verify", navState = args[0] == "nav-state", help = args[0] == "help", ui = args[0] == "ui", helpMenu = args[0] == "help-menu";
        if (args[0] != "shoot" && !specimens && !folderSearch && !correct && !google && !duplicates && !similar && !sharing && !settingsTabs && !undo && !verify && !navState && !help && !ui && !helpMenu || args.Length < 3) return 2;
        if (HiddenDesktop.Rerun() is { } code) return code; // the windows open on a desktop nobody sees

        string output = Path.GetFullPath(args[2]);
        Directory.CreateDirectory(output);
        // Application's constructor queues OnStartup, which would take the single-instance lock (or, with WBFonts
        // already running, bring that copy forward and shut this one down) and add a tray icon. This tool opens the
        // demo library itself, so that queued startup is dropped.
        DispatcherHookEventHandler dropStartup = (_, e) =>
        {
            var method = (Delegate?)typeof(DispatcherOperation).GetField("_method", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(e.Operation);
            if (method?.Target is App.App) e.Operation.Abort();
        };
        Dispatcher.CurrentDispatcher.Hooks.OperationPosted += dropStartup;
        var app = new App.App();
        Dispatcher.CurrentDispatcher.Hooks.OperationPosted -= dropStartup;
        app.InitializeComponent();
        int exit = 0;
        Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
        {
            try
            {
                if (folderSearch) await ShootFolderSearch(app, data, output, Path.GetFullPath(args[3]));
                else if (correct) await ShootCorrectDialog(app, data, output);
                else if (google) await ShootGooglePreviews(app, data, output);
                else if (duplicates) await ShootDuplicates(app, data, output);
                else if (similar) await ShootSimilar(app, data, output);
                else if (sharing) await ShootSharing(app, data, output);
                else if (settingsTabs) await ShootSettingsTabs(app, data, output);
                else if (undo) await TryUndo(app, output);
                else if (verify) await ShootVerify(app, output);
                else if (navState) await TryNavState(app);
                else if (help) await ShootHelp(app, output);
                else if (helpMenu) await ShootHelpMenu(data, output);
                else if (ui) await ShootUi(data, output);
                else if (specimens) await ShootSpecimens(app, data, output);
                else await Shoot(app, data, output);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); exit = 1; }
            finally
            {
                try { app.Engine?.Activation.UnloadAll(); } catch { }
                app.ExitApplication();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        Dispatcher.Run();
        return exit;
    }

    // ---- demo library --------------------------------------------------------

    static readonly (string Library, string[] Families)[] DemoLibraries =
    {
        ("Studio", ["Figtree", "Plus Jakarta Sans", "Manrope", "Space Grotesk", "IBM Plex Sans", "IBM Plex Mono", "JetBrains Mono", "Work Sans",
                    "Familjen Grotesk", "Sora", "Outfit", "Lexend", "Schibsted Grotesk", "Unbounded", "Syne"]),
        ("Editorial", ["Crimson Pro", "Playfair Display", "EB Garamond", "Cormorant Garamond", "Lora", "Spectral", "Libre Baskerville",
                       "Libre Caslon Text", "DM Serif Display", "Instrument Serif", "Young Serif", "Gloock", "Roboto Slab"]),
        ("Display & Script", ["Bebas Neue", "Abril Fatface", "Anton", "Caveat", "Pacifico", "Oswald", "Archivo Black", "Rubik", "Barlow", "Josefin Sans", "Righteous"]),
    };

    static readonly (string Library, string Set, string? Parent, string[] Families)[] DemoSets =
    {
        ("Studio", "Product UI", null, ["Figtree", "Plus Jakarta Sans", "Manrope", "IBM Plex Sans", "Lexend"]),
        ("Studio", "Code & data", null, ["IBM Plex Mono", "JetBrains Mono", "Space Grotesk"]),
        ("Studio", "Northwind rebrand", null, ["Familjen Grotesk", "Schibsted Grotesk", "Unbounded"]),
        ("Studio", "Headlines", "Northwind rebrand", ["Unbounded", "Syne"]),
        ("Editorial", "Magazine", null, ["Playfair Display", "DM Serif Display", "Instrument Serif", "Gloock", "Young Serif"]),
        ("Editorial", "Features", "Magazine", ["Instrument Serif", "Gloock"]),
        ("Editorial", "Book interiors", null, ["Crimson Pro", "EB Garamond", "Libre Baskerville", "Libre Caslon Text", "Spectral", "Lora"]),
        ("Display & Script", "Posters", null, ["Bebas Neue", "Abril Fatface", "Anton", "Archivo Black", "Oswald"]),
        ("Display & Script", "Handwritten", null, ["Caveat", "Pacifico"]),
    };

    static async Task<int> BuildDemo(string data, bool isolated)
    {
        if (File.Exists(Path.Combine(data, CatalogueRegistry.DefaultFileName))) { Console.Error.WriteLine($"{data} already has a library database."); return 1; }
        string stage = Path.Combine(Path.GetTempPath(), "WBFonts-demo-stage");
        using (var staging = isolated ? IsolatedEngine(stage) : new Engine(dataFolder: stage))
        {
            var have = staging.Database.GetFaces(new FaceQuery { LibraryKind = LibraryKind.Google }).Select(f => f.Family).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var family in DemoLibraries.SelectMany(l => l.Families).Where(f => !have.Contains(f)))
            {
                Console.WriteLine($"Downloading {family}");
                await staging.GoogleFonts.InstallFamilyAsync(family);
            }
        }

        using var engine = isolated ? IsolatedEngine(data) : new Engine(dataFolder: data);
        var db = engine.Database;
        var libraries = new Dictionary<string, long>();
        foreach (var (name, families) in DemoLibraries)
        {
            var library = db.CreateLibrary(name);
            libraries[name] = library.Id;
            // Leave out optical-size and width variants, which Google ships as separate families ("Inter 18pt", "… Condensed").
            var files = families.SelectMany(f => Directory.EnumerateFiles(Path.Combine(Engine.GoogleFolderFor(Path.Combine(stage, CatalogueRegistry.DefaultFileName)), f)))
                .Where(p => p.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) && !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(p), @"Condensed|Expanded|\d+pt"));
            var result = engine.Library.Import(library.Id, files, copyToVault: true);
            Console.WriteLine($"{name}: {result.FacesAdded} faces");
        }
        await engine.GoogleFonts.RefreshCatalogueAsync();
        foreach (var family in new[] { "Poppins", "Montserrat", "Raleway" }) await engine.GoogleFonts.InstallFamilyAsync(family);

        List<long> Faces(string library, IEnumerable<string> families) => db.GetFaces(new FaceQuery { LibraryId = libraries[library] })
            .Where(f => families.Contains(f.Family, StringComparer.OrdinalIgnoreCase)).Select(f => f.Id).ToList();
        var sets = new Dictionary<string, long>();
        foreach (var (library, name, parent, families) in DemoSets)
        {
            var set = db.CreateSet(libraries[library], name, parent is null ? null : sets[parent]);
            sets[name] = set.Id;
            db.AddFacesToSet(set.Id, Faces(library, families));
        }

        var all = db.GetFaces(new FaceQuery { ManagedOnly = true });
        string[] favouriteFamilies = ["Crimson Pro", "Figtree", "Instrument Serif", "Gloock", "JetBrains Mono", "EB Garamond"];
        db.SetFavorite(all.Where(f => favouriteFamilies.Contains(f.Family) && f.Style is "Regular" or "Italic" or "Bold").Select(f => f.Id).ToList(), true);
        db.AddTag(all.Where(f => f.Family is "Familjen Grotesk" or "Schibsted Grotesk" or "Unbounded").Select(f => f.Id).ToList(), "client: Northwind");
        db.AddTag(all.Where(f => f.Family is "Crimson Pro" or "Figtree" or "Plus Jakarta Sans").Select(f => f.Id).ToList(), "body text");
        db.AddTag(all.Where(f => f.Family is "Crimson Pro" or "Instrument Serif" or "Playfair Display" or "Gloock").Select(f => f.Id).ToList(), "magazine");
        if (all.FirstOrDefault(f => f.Family == "Crimson Pro" && f.Style == "Regular") is { } crimson)
            db.SetComment(crimson.Id, "Body text for the spring issue. Pair with Instrument Serif for headlines and captions.");
        if (!isolated) engine.RefreshExternalSources();
        Console.WriteLine($"Demo library ready in {data}");
        return 0;
    }

    // ---- screenshots ---------------------------------------------------------

    static async Task Shoot(App.App app, string data, string output)
    {
        string catalogue = Path.Combine(data, CatalogueRegistry.DefaultFileName);
        var db0 = new Engine(dataFolder: data);
        db0.Database.SetSetting(PreferencesWindow.ThemeKey, "Dark");
        db0.Database.SetSetting(PreferencesWindow.AccentKey, "Butter");
        db0.Database.SetSetting("ui.groupByFamily", "0");
        db0.Database.SetSetting("ui.viewMode", "fonts");
        db0.Database.SetSetting("ui.previewSize", "30");
        db0.Database.SetSetting("ui.specimenSize", "58");
        db0.Database.SetSetting("ui.specimenDetailsHidden", "1");
        db0.Database.SetSetting("ui.previewText", "Quiet mornings bring sharp, vivid ideas");
        db0.Dispose();

        if (!app.OpenCatalogue(catalogue)) throw new InvalidOperationException("Could not open " + catalogue);
        var engine = app.Engine!;
        var db = engine.Database;
        var w = (MainWindow)Get(app, "_window")!;
        w.Width = 1400; w.Height = 840;
        w.Left = 40; w.Top = 40;
        await Wait(4000); // background refresh of Windows and Adobe fonts

        // A few families active, so the list shows both states.
        var managed = db.GetFaces(new FaceQuery { ManagedOnly = true });
        var active = managed.Where(f => f.Family is "Abril Fatface" or "Crimson Pro" or "Figtree" or "Instrument Serif" or "JetBrains Mono" or "Gloock"
            || f.Family == "Plus Jakarta Sans" && f.Style is "Regular" or "Medium" or "Bold").Select(f => f.Id).ToList();
        engine.Activation.Activate(active, ActivationMode.Temporary);

        // 1. Hero: the Display & Script library as specimens, with Abril Fatface selected.
        await SpecimensShot(w, output, "hero.png");

        // 2. Families view of the Studio library.
        SelectNav(w, "Studio");
        Field<RadioButton>(w, "ViewFamilies").IsChecked = true;
        await Wait(1800);
        SelectFace(w, f => f.Family == "Figtree" && f.Style == "Regular");
        w.ShowStatus("");
        await Save(w, output, "families.png");
        Field<RadioButton>(w, "ViewFonts").IsChecked = true;
        await Wait(1200);

        // 3. The family page for Plus Jakarta Sans.
        var family = Items(w).Where(f => f.Family == "Plus Jakarta Sans").ToList();
        Call(w, "OpenFamily", family, family.FirstOrDefault(f => f.Row.Style == "Bold"), null);
        await Wait(800);
        var styles = Field<ListBox>(w, "StylesPane");
        styles.ScrollIntoView(styles.Items[styles.Items.Count - 1]);
        styles.UpdateLayout();
        styles.ScrollIntoView(styles.Items[2]);
        w.ShowStatus("");
        await Save(w, output, "family.png", 2500);
        Call(w, "CloseFamily");
        await Wait(600);

        // 4. Find similar fonts.
        SelectNav(w, "Editorial");
        await Wait(1500);
        SelectFace(w, f => f.Family == "Playfair Display" && f.Style == "Bold");
        Call(w, "OnFindSimilar", w, new RoutedEventArgs());
        for (int i = 0; i < 1200 && (bool)Get(w, "_busy")!; i++) await Wait(500);
        await Wait(1500);
        var source = Items(w).First();
        Field<ListView>(w, "FaceList").SelectedItem = source;
        Field<ListView>(w, "FaceList").ScrollIntoView(source);
        await Save(w, output, "similar.png", 2500);

        // 5. Google Fonts catalogue.
        SelectNav(w, "Browse all families");
        await Wait(4000);
        w.ShowStatus("1,961 families. Double-click one to download it.");
        await Save(w, output, "google.png", 2500);

        // 6. Light theme, Sky accent: the Posters set.
        Theme.Apply("Light", "Sky");
        SelectNav(w, "Posters");
        await Wait(1500);
        SelectFace(w, f => f.Family == "Abril Fatface");
        w.ShowStatus("Posters: 5 families in Display & Script.");
        await Save(w, output, "light.png");
        Theme.Apply("Dark", "Butter");
        await Wait(800);

        // 7. Glyph browser.
        SelectNav(w, "Editorial");
        await Wait(1500);
        var garamond = SelectFace(w, f => f.Family == "EB Garamond" && f.Style == "Italic");
        var glyphs = new GlyphWindow(garamond) { Owner = w };
        glyphs.Show();
        glyphs.Width = 1000; glyphs.Height = 720;
        await Wait(1500);
        var rows = (List<GlyphCell[]>)Get(glyphs, "_rows")!;
        if (rows.SelectMany(r => r).FirstOrDefault(c => c.Code == '&') is { } amp) Call(glyphs, "Select", amp);
        await Save(glyphs, output, "glyphs.png");
        glyphs.Close();

        // 8. Preferences.
        var settings = new PreferencesWindow(db, app.Engine!.VaultFolder) { Owner = w };
        settings.Show();
        await Save(settings, output, "settings.png");
        settings.Close();

        engine.Activation.Deactivate(active);
    }

    /// <summary>The Specimens view on its own, for trying it out: the same set-up as the hero shot.</summary>
    static async Task ShootSpecimens(App.App app, string data, string output)
    {
        var db0 = new Engine(dataFolder: data);
        db0.Database.SetSetting(PreferencesWindow.ThemeKey, "Dark");
        db0.Database.SetSetting(PreferencesWindow.AccentKey, "Butter");
        db0.Database.SetSetting("ui.viewMode", "fonts");
        db0.Database.SetSetting("ui.specimenSize", "58");
        db0.Database.SetSetting("ui.specimenDetailsHidden", "1");
        db0.Database.SetSetting("ui.previewText", "Quiet mornings bring sharp, vivid ideas");
        db0.Dispose();
        if (!app.OpenCatalogue(Path.Combine(data, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the demo library");
        var w = (MainWindow)Get(app, "_window")!;
        w.Width = 1400; w.Height = 840;
        w.Left = 40; w.Top = 40;
        await Wait(3000);
        var engine = app.Engine!;
        var active = engine.Database.GetFaces(new FaceQuery { ManagedOnly = true })
            .Where(f => f.Family is "Abril Fatface" or "Pacifico" || f.Family == "Caveat" && f.Style == "Regular").Select(f => f.Id).ToList();
        engine.Activation.Activate(active, ActivationMode.Temporary);
        await SpecimensShot(w, output, "specimens.png");
        engine.Activation.Deactivate(active);
    }

    /// <summary>Display &amp; Script as specimens from the top, Abril Fatface selected so its activation choices show.</summary>
    static async Task SpecimensShot(MainWindow w, string output, string name)
    {
        SelectNav(w, "Display & Script");
        Field<RadioButton>(w, "ViewSpecimens").IsChecked = true;
        await Wait(1800);
        TopOfList(w, f => f.Family == "Abril Fatface");
        SelectFace(w, f => f.Family == "Abril Fatface");
        w.ShowStatus("Activated Abril Fatface Regular until you sign out.");
        await Save(w, output, name, 2500);
        Field<RadioButton>(w, "ViewFonts").IsChecked = true;
        await Wait(1200);
    }

    /// <summary>Tools › Search folder for fonts: scans a folder, then adds two of the fonts not in WBFonts.</summary>
    static async Task ShootFolderSearch(App.App app, string data, string output, string folder)
    {
        var db0 = new Engine(dataFolder: data);
        db0.Database.SetSetting(PreferencesWindow.ThemeKey, "Dark");
        db0.Database.SetSetting(PreferencesWindow.AccentKey, "Butter");
        db0.Dispose();
        if (!app.OpenCatalogue(Path.Combine(data, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        w.Left = 40; w.Top = 40;
        await Wait(3000);
        Call(w, "OnSearchFolder", w, new RoutedEventArgs());
        var search = (FolderSearchWindow)Get(w, "_folderSearch")!;
        search.Width = 1120; search.Height = 720;
        Field<TextBox>(search, "FolderBox").Text = folder;
        Field<CheckBox>(search, "HideKnownBox").IsChecked = false;
        Call(search, "StartScan");
        await Wait(4000);
        await Save(search, output, "folder-search.png");

        var group = Field<CheckBox>(search, "GroupBox");
        group.IsChecked = true;
        await Wait(1000);
        if (Field<ListBox>(search, "Results").Items.OfType<FoundFamily>().FirstOrDefault(f => f.Faces.Count > 1) is { } family) family.IsExpanded = true;
        await Wait(1500);
        await Save(search, output, "folder-search-families.png");
        Console.WriteLine("families: " + Field<TextBlock>(search, "CountText").Text);
        group.IsChecked = false;
        await Wait(1000);

        var results = Field<ListBox>(search, "Results");
        foreach (var f in results.Items.OfType<FoundFont>().Where(f => f.Known == KnownState.New).Take(2)) results.SelectedItems.Add(f);
        Call(search, "OnAdd", search, new RoutedEventArgs());
        await Wait(4000);
        Field<CheckBox>(search, "HideKnownBox").IsChecked = true;
        Field<TextBox>(search, "FilterBox").Text = "arabic";
        await Wait(1000);
        await Save(search, output, "folder-search-added.png");
        Console.WriteLine("status: " + Field<TextBlock>(search, "StatusText").Text);
        Console.WriteLine("count: " + Field<TextBlock>(search, "CountText").Text);
        Console.WriteLine("main news: " + News(w));
    }

    /// <summary>
    /// A library shared through its font folder (DATAFOLDER's database must have sharing on): the main window once the
    /// first background pass has run, and Preferences with the other computers listed.
    /// </summary>
    static async Task ShootSharing(App.App app, string data, string output)
    {
        if (!app.OpenCatalogue(Path.Combine(data, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        w.Width = 1400; w.Height = 840;
        var engine = app.Engine!;
        // Windows and Adobe fonts are read first, then the first sharing pass runs and says what it did.
        string Status() => Field<System.Windows.Controls.TextBlock>(w, "StatusText").Text;
        for (int i = 0; i < 60 && !Status().StartsWith("Shared library", StringComparison.Ordinal); i++) await Wait(1000);
        Console.WriteLine("status: " + Status());
        Console.WriteLine($"fonts: {engine.Database.GetCounts().Faces:N0}; libraries: {string.Join(", ", engine.Database.GetLibraries().Select(l => l.Name))}");
        await Save(w, output, "sharing-main.png");
        var settings = new PreferencesWindow(engine.Database, engine.VaultFolder, null, null, null, engine.Sharing, _ => { },
            () => Task.FromResult<WBFonts.Core.Sharing.SyncReport?>(engine.SyncNow())) { Owner = w };
        settings.Show();
        await Save(settings, output, "sharing-settings.png");
        settings.Close();
    }

    /// <summary>Removes three fonts with Del and undoes it, then deletes their files and undoes that, reporting each step.</summary>
    static async Task TryUndo(App.App app, string output)
    {
        if (!app.OpenCatalogue(Path.Combine(Environment.GetEnvironmentVariable("WBFONTS_DATA")!, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        w.Width = 1400; w.Height = 840;
        await Wait(2000);
        var db = app.Engine!.Database;
        SelectNav(w, "Editorial");
        await Wait(800);
        var list = Field<ListView>(w, "FaceList");
        string Status() => News(w);
        int Count() => db.GetCounts().Faces;
        list.SelectedItems.Clear();
        foreach (var item in list.Items.Cast<object>().OfType<FaceItem>().Where(f => f.Row.Storage == StorageKind.Vault).Take(3)) list.SelectedItems.Add(item);
        var picked = list.SelectedItems.Cast<FaceItem>().Select(f => (f.Id, f.FilePath)).ToList();
        Console.WriteLine($"before: {Count()} fonts; picked {string.Join(", ", picked.Select(p => Path.GetFileName(p.FilePath)))}");
        list.Focus();
        Call(w, "OnRemoveFaces", w, new RoutedEventArgs()); // what Del does outside a set
        await Wait(1500);
        Console.WriteLine($"after Del: {Count()} fonts; files still there: {picked.All(p => File.Exists(p.FilePath))}; status: {Status()}");
        Call(w, "Undo");
        await Wait(1500);
        Console.WriteLine($"after Ctrl+Z: {Count()} fonts; back with same ids: {picked.All(p => db.GetFace(p.Id) is not null)}; status: {Status()}");

        list.SelectedItems.Clear();
        foreach (var item in list.Items.Cast<object>().OfType<FaceItem>().Where(f => picked.Any(p => p.Id == f.Id))) list.SelectedItems.Add(item);
        bool Fav() => db.GetFace(picked[0].Id)!.Favorite;
        bool was = Fav();
        Call(w, "OnToggleFavorite", w, new RoutedEventArgs());
        Console.WriteLine($"favourite {was} -> {Fav()}");
        Call(w, "Undo");
        await Wait(500);
        Console.WriteLine($"after Ctrl+Z: favourite {Fav()}; status: {Status()}");
        Call(w, "Undo");
        await Wait(300);
        Console.WriteLine($"with nothing left: {Status()}");
    }

    /// <summary>Tools › Verify database, then Verify font folder, each once its check has finished.</summary>
    static async Task ShootVerify(App.App app, string output)
    {
        if (!app.OpenCatalogue(Path.Combine(Environment.GetEnvironmentVariable("WBFONTS_DATA")!, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        await Wait(1500);
        Call(w, "OpenVerify", false);
        var verify = Field<VerifyWindow>(w, "_verify");
        foreach (bool folder in new[] { false, true })
        {
            if (folder) { Field<RadioButton>(verify, "ModeFolder").IsChecked = true; verify.Start(); }
            for (int i = 0; i < 60 && Get(verify, "_report") is null; i++) await Wait(250);
            Console.WriteLine($"{(folder ? "folder" : "database")}: {Field<TextBlock>(verify, "SummaryText").Text}");
            await Save(verify, output, folder ? "verify-folder.png" : "verify-database.png", 600);
        }
    }

    static async Task ShootHelp(App.App app, string output)
    {
        if (!app.OpenCatalogue(Path.Combine(Environment.GetEnvironmentVariable("WBFONTS_DATA")!, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        await Wait(800);
        var help = HelpCommands.Show(w);
        Console.WriteLine($"{HelpContent.Topics.Count} topics: " + string.Join(" | ", HelpContent.Topics.Select(t => $"{t.Group}/{t.Title}")));
        await Save(help, output, "help-start.png", 800);
        foreach (var anchor in new[] { HelpContent.FaqAnchor, "keyboard-shortcuts", "several-computers-one-library", "command-line" })
        {
            if (!help.ShowTopic(anchor)) Console.WriteLine("no topic for " + anchor);
            await Save(help, output, $"help-{anchor}.png", 600);
        }
        Field<TextBox>(help, "SearchBox").Text = "sign in";
        await Save(help, output, "help-search.png", 600);
        Theme.Apply("Light", "Sky");
        Field<TextBox>(help, "SearchBox").Text = "";
        help.ShowTopic("keyboard-shortcuts");
        await Save(help, output, "help-light.png", 600);
        Theme.Apply("Dark", "Butter");
    }

    /// <summary>Folds the library holding a selected set, refreshes the sidebar, then rebuilds it as a restart would.</summary>
    static async Task TryNavState(App.App app)
    {
        if (!app.OpenCatalogue(Path.Combine(Environment.GetEnvironmentVariable("WBFONTS_DATA")!, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        await Wait(1500);
        var nav = Field<TreeView>(w, "Nav");
        IEnumerable<NavNode> Roots() => (IEnumerable<NavNode>)nav.ItemsSource;
        NavNode Node(string title) => FindPath(Roots(), title)![^1];
        var library = Roots().Single(r => r.Key == "h:libraries").Children.First(l => l.Children.Count > 0);
        var set = library.Children[0];
        Console.WriteLine($"library {library.Title}, set {set.Title}");
        Call(w, "SelectNav", set.Key);
        await Wait(500);
        library = Node(library.Title);
        library.IsExpanded = false;
        Node("Smart sets").IsExpanded = false;
        await Wait(800); // the save waits a moment
        Call(w, "BuildNavigation");
        await Wait(300);
        Console.WriteLine($"after a refresh: {library.Title} open={Node(library.Title).IsExpanded}, Smart sets open={Node("Smart sets").IsExpanded}, selected={((NavNode)Get(w, "_node")!).Title}");
        nav.ItemsSource = null; // as when WBFonts starts
        Call(w, "BuildNavigation");
        await Wait(300);
        Console.WriteLine($"after a restart: {library.Title} open={Node(library.Title).IsExpanded}, Smart sets open={Node("Smart sets").IsExpanded}, selected={((NavNode)Get(w, "_node")!).Title}");
        Node(library.Title).IsExpanded = true;
        await Wait(800);
        nav.ItemsSource = null;
        Call(w, "BuildNavigation");
        Console.WriteLine($"opened again, restart: {library.Title} open={Node(library.Title).IsExpanded}, {set.Title} open={Node(set.Title).IsExpanded}");
    }

    /// <summary>Preferences, once on each of its tabs.</summary>
    static async Task ShootSettingsTabs(App.App app, string data, string output)
    {
        if (!app.OpenCatalogue(Path.Combine(data, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        await Wait(2000);
        var engine = app.Engine!;
        var settings = new PreferencesWindow(engine.Database, engine.VaultFolder, null, engine.GooglePreviews, () => { }, engine.Sharing, _ => { },
            () => Task.FromResult<WBFonts.Core.Sharing.SyncReport?>(null)) { Owner = w };
        settings.Show();
        foreach (var tab in new[] { "TabAppearance", "TabFolder", "TabFonts" })
        {
            Field<TabItem>(settings, tab).IsSelected = true;
            await Save(settings, output, $"settings-{tab}.png", 600);
            Console.WriteLine($"{tab}: {settings.ActualWidth}x{settings.ActualHeight}");
        }
        settings.Close();
    }

    /// <summary>Google Fonts previews: the list at the top, how many samples that fetched, then scrolled halfway down.</summary>
    static async Task ShootGooglePreviews(App.App app, string data, string output)
    {
        var db0 = new Engine(dataFolder: data);
        db0.Database.SetSetting(PreferencesWindow.ThemeKey, "Dark");
        db0.Database.SetSetting("ui.previewSize", "26");
        db0.Database.SetSetting("ui.previewText", "Quiet mornings bring sharp, vivid ideas");
        db0.Dispose();
        if (!app.OpenCatalogue(Path.Combine(data, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        w.Width = 1400; w.Height = 840;
        await Wait(2000);
        await app.Engine!.GoogleFonts.RefreshCatalogueAsync(); // fills in each family's styles, designers and axes
        SelectNav(w, "Browse all families");
        string folder = app.Engine!.GooglePreviews.Folder;
        int Count() => Directory.Exists(folder) ? Directory.GetFiles(folder, "*.ttf", SearchOption.AllDirectories).Length : 0;
        await Wait(8000);
        Console.WriteLine($"samples after opening: {Count()} of {Field<ListView>(w, "GoogleList").Items.Count} families");
        await Save(w, output, "google-top.png", 500);
        var list = Field<ListView>(w, "GoogleList");
        var viewer = FindChild<ScrollViewer>(list)!;
        // Fly past most of the list quickly, then stop halfway.
        for (int i = 1; i <= 20; i++) { viewer.ScrollToVerticalOffset(viewer.ScrollableHeight * i / 40); await Task.Delay(30); await Dispatcher.Yield(DispatcherPriority.Render); }
        await Wait(8000);
        Console.WriteLine($"samples after scrolling halfway: {Count()}");
        await Save(w, output, "google-middle.png", 500);
        foreach (var bar in FindAll<System.Windows.Controls.Primitives.ScrollBar>(list).Where(b => b.IsVisible))
        {
            var track = FindAll<System.Windows.Controls.Primitives.Track>(bar).First();
            Console.WriteLine($"  scroll bar {bar.Orientation}: thumb {track.Thumb.ActualWidth:0} x {track.Thumb.ActualHeight:0}, visible: {track.Thumb.IsVisible}");
        }
        // Open a family, select one of its styles, and show the details.
        viewer.ScrollToVerticalOffset(0);
        var rows = (System.Collections.ObjectModel.ObservableCollection<GoogleItem>)list.ItemsSource;
        var family = rows.First(r => r.FamilyName == "Playfair Display");
        family.IsExpanded = true;
        list.SelectedItem = rows[rows.IndexOf(family) + 5];
        list.ScrollIntoView(rows[rows.IndexOf(family) + 8]);
        await Wait(6000);
        await Save(w, output, "google-expanded.png", 500);
        list.SelectedItem = family;
        await Wait(3000);
        await Save(w, output, "google-family-details.png", 500);

        var settings = new PreferencesWindow(app.Engine.Database, app.Engine.VaultFolder, null, app.Engine.GooglePreviews, () => Call(w, "OnClearGooglePreviews")) { Owner = w };
        settings.Show();
        await Save(settings, output, "settings-previews.png");
        settings.Close();
    }

    static IEnumerable<T> FindAll<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) yield return t;
            foreach (var c in FindAll<T>(child)) yield return c;
        }
    }

    static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>The Correct details dialog for a few styles of one family, and for one font.</summary>
    /// <summary>Duplicates with only your libraries shown, so each row has to say where its twin is.</summary>
    static async Task ShootDuplicates(App.App app, string data, string output)
    {
        if (!app.OpenCatalogue(Path.Combine(data, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        w.Width = 1400; w.Height = 840;
        await Wait(2000);
        var engine = app.Engine!;
        // A copy of one demo family in a second library makes duplicates of your own, beside any Windows or Adobe twins.
        var faces = engine.Database.GetFaces(new FaceQuery { ManagedOnly = true });
        var family = faces.Where(f => f.Storage == StorageKind.Vault).GroupBy(f => f.Family).First(g => g.Count() >= 2).ToList();
        string copies = Path.Combine(data, "duplicate-copies");
        foreach (var f in family) { Directory.CreateDirectory(copies); File.Copy(f.FilePath, Path.Combine(copies, Path.GetFileName(f.FilePath)), true); }
        var other = engine.Database.GetLibraries().FirstOrDefault(l => l.Kind == LibraryKind.Local && l.Id != family[0].LibraryId) ?? engine.Database.CreateLibrary("Second");
        engine.Library.Import(other.Id, new[] { copies }, copyToVault: false);
        Call(w, "BuildNavigation");
        SelectNav(w, "Duplicates");
        await Wait(2500);
        Console.WriteLine($"duplicates listed: {Field<ListView>(w, "FaceList").Items.Count}");        await Save(w, output, "duplicates.png", 500);
    }

    /// <summary>
    /// Find similar twice, the second time from a result scrolled down to: each search gets a sidebar row and starts at the
    /// top. Then the searches are made to look 31 minutes old to check they clear.
    /// </summary>
    static async Task ShootSimilar(App.App app, string data, string output)
    {
        if (!app.OpenCatalogue(Path.Combine(data, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        w.Width = 1400; w.Height = 840;
        await Wait(2000);
        SelectNav(w, "Editorial");
        await Wait(1500);
        SelectFace(w, f => f.Family == "EB Garamond");
        Call(w, "OnFindSimilar", w, new RoutedEventArgs());
        for (int i = 0; i < 120 && ((NavNode?)Get(w, "_node"))?.SimilarTo is null; i++) await Wait(1000); // the first search studies every font
        await Wait(1500);
        var list = Field<ListView>(w, "FaceList");
        var viewer = FindChild<ScrollViewer>(list)!;
        viewer.ScrollToVerticalOffset(viewer.ScrollableHeight * 0.6);
        await Wait(800);
        Console.WriteLine($"first search: {list.Items.Count} rows, scrolled to {viewer.VerticalOffset:0}");
        // Right-click a result further down and find fonts like it.
        var lower = list.Items.Cast<FaceItem>().Skip(40).First();
        list.SelectedItems.Clear();
        list.SelectedItem = lower;
        Call(w, "OnFindSimilar", w, new RoutedEventArgs());
        await Wait(2000);
        var node = (NavNode)Get(w, "_node")!;
        var rows = ((IEnumerable<NavNode>)Field<TreeView>(w, "Nav").ItemsSource).First(n => n.Key == "h:similar").Children.Select(c => c.Title).ToList();
        Console.WriteLine($"second search: showing '{node.Title}', first row {list.Items.Cast<FaceItem>().First().Name}, scrolled to {FindChild<ScrollViewer>(list)!.VerticalOffset:0}");
        Console.WriteLine("sidebar: " + string.Join(" | ", rows));
        await Save(w, output, "similar.png", 500);

        Call(w, "BuildNavigation");
        await Wait(500);
        Console.WriteLine($"plain rebuild: viewing {((NavNode?)Get(w, "_node"))?.Key}");
        SelectNav(w, "Editorial");
        await Wait(800);
        Call(w, "BuildNavigation");
        await Wait(500);
        Console.WriteLine($"plain rebuild on a library: viewing {((NavNode?)Get(w, "_node"))?.Key}");
        SelectNav(w, "Like Minion Pro Semibold");
        await Wait(800);
        // Thirty-one minutes later: the one not being looked at clears now, the one on screen once you leave it.
        var searches = (System.Collections.IList)Get(w, "_similarSearches")!;
        for (int i = 0; i < searches.Count; i++)
        {
            var s = searches[i]!;
            var made = s.GetType().GetProperty("Made")!;
            var copy = s.GetType().GetMethod("<Clone>$")!.Invoke(s, null)!;
            s.GetType().GetProperty("Made")!.GetSetMethod(true)!.Invoke(copy, new object[] { DateTime.Now.AddMinutes(-31) });
            searches[i] = copy;
        }
        Call(w, "PruneSimilarSearches");
        await Wait(500);
        Console.WriteLine($"after 31 minutes, still viewing {((NavNode?)Get(w, "_node"))?.Title}: {searches.Count} search(es) kept");
        SelectNav(w, "All fonts");
        await Wait(1000);
        bool header = ((IEnumerable<NavNode>)Field<TreeView>(w, "Nav").ItemsSource).Any(n => n.Key == "h:similar");
        Console.WriteLine($"after leaving: {searches.Count} search(es), sidebar section shown: {header}");
    }

    static async Task ShootCorrectDialog(App.App app, string data, string output)
    {
        if (!app.OpenCatalogue(Path.Combine(data, CatalogueRegistry.DefaultFileName))) throw new InvalidOperationException("Could not open the catalogue");
        var w = (MainWindow)Get(app, "_window")!;
        await Wait(2000);
        var faces = app.Engine!.Database.GetFaces(new FaceQuery { ManagedOnly = true });
        var family = faces.GroupBy(f => f.Family).First(g => g.Count() >= 3).Take(3).ToList();
        foreach (var (name, list) in new[] { ("correct-several.png", family), ("correct-one.png", family.Take(1).ToList()) })
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                var dialog = app.Windows.OfType<Window>().Where(x => x != w && x.IsVisible).ToList() is var open && open.Count > 0 ? open.FirstOrDefault(x => x.Title.StartsWith("Correct")) ?? open[0] : w;
                await Save(dialog, output, name, 300);
                dialog.Close();
            };
            timer.Start();
            var answer = Dialogs.CorrectFonts(w, list, faces.Select(f => f.Family), WBFonts.Core.Fonts.Classifier.All, faces.Select(f => f.Foundry));
            Console.WriteLine(name + ": " + (answer is null ? "cancelled" : "answered"));
        }
    }

    /// <summary>
    /// The windows the shared UI standard covers, on an isolated copy of the demo library. The app's own startup, its update
    /// check and the Adobe bridge never run, and the sign-in setting shown is a stand-in for the real one.
    /// </summary>
    static async Task ShootHelpMenu(string data, string output)
    {
        using var engine = IsolatedEngine(data);
        engine.EnsureDefaultLibrary();
        if (engine.Database.GetCounts().Faces == 0)
        {
            // Copies of a few fonts every Windows PC has, so the list isn't empty. Nothing is activated.
            string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            var files = new[] { "georgia.ttf", "georgiab.ttf", "georgiai.ttf", "constan.ttf", "corbel.ttf", "candara.ttf", "trebuc.ttf", "verdana.ttf", "gabriola.ttf", "impact.ttf" }
                .Select(f => Path.Combine(fonts, f)).Where(File.Exists);
            engine.Library.Import(engine.Database.GetLibraries().First().Id, files, copyToVault: true);
        }
        foreach (var (mode, accent) in new[] { ("Dark", "Butter"), ("Light", "Sky") })
        {
            string look = mode.ToLowerInvariant();
            engine.Database.SetSetting(PreferencesWindow.ThemeKey, mode);
            engine.Database.SetSetting(PreferencesWindow.AccentKey, accent);
            Theme.Apply(mode, accent);
            var w = new MainWindow(engine) { Left = 40, Top = 40 };
            w.Show();
            w.Width = 1200; w.Height = 760;
            await Wait(1500);
            await SaveWithMenu(w, "_Help", output, $"help-menu-{look}.png");

            var help = HelpCommands.Show(w);
            help.Width = 1040; help.Height = 760;
            await Save(help, output, $"help-window-{look}.png", 800);
            Field<TextBox>(help, "SearchBox").Text = "back up";
            await Save(help, output, $"help-search-{look}.png", 800);
            help.Close();

            var about = Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                await Wait(600);
                var dialog = Application.Current.Windows.OfType<Window>().Last(x => x != w && x.IsVisible);
                await Save(dialog, output, $"about-{look}.png", 300);
                dialog.Close();
            }, DispatcherPriority.ApplicationIdle);
            HelpCommands.About(w);
            await about.Task.Unwrap();
            w.CloseForExit();

            var start = new StartWindow { Left = 40, Top = 40 };
            Theme.Apply(mode, accent);
            start.Show();
            await Save(start, output, $"start-window-{look}.png", 800);
            await SaveWithMenu(start, "_Help", output, $"start-window-help-menu-{look}.png");
            start.Height = 830; // room for the whole menu, which on screen may reach below the window
            await SaveWithMenu(start, "_File", output, $"start-window-file-menu-{look}.png");
            start.CloseQuietly();
        }
    }

    /// <summary>
    /// A window with one of its menus open. Windows closes a popup at once on a desktop that isn't showing, so the menu's own
    /// content is taken out of its popup and laid over the window where the popup would be.
    /// </summary>
    static async Task SaveWithMenu(Window window, string header, string folder, string name)
    {
        var menu = Field<Menu>(window, "MenuBar").Items.OfType<MenuItem>().First(m => (string)m.Header == header);
        var popup = FindPopup(menu) ?? throw new InvalidOperationException("The menu has no popup.");
        var content = (FrameworkElement)popup.Child;
        popup.Child = null;
        var root = Field<Grid>(window, "Root");
        var at = menu.TranslatePoint(new Point(popup.HorizontalOffset, menu.ActualHeight + popup.VerticalOffset), root);
        var layer = new Canvas { IsHitTestVisible = false };
        Grid.SetRowSpan(layer, 10);
        Grid.SetColumnSpan(layer, 10);
        Panel.SetZIndex(layer, 1000);
        Canvas.SetLeft(content, at.X);
        Canvas.SetTop(content, at.Y);
        layer.Children.Add(content);
        root.Children.Add(layer);
        await Save(window, folder, name, 500);
        root.Children.Remove(layer);
        layer.Children.Clear();
        popup.Child = content;
    }

    static System.Windows.Controls.Primitives.Popup? FindPopup(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child as System.Windows.Controls.Primitives.Popup is { } popup || (popup = FindPopup(child)!) is not null) return popup;
        }
        return null;
    }

    static async Task ShootUi(string data, string output)
    {
        using var engine = IsolatedEngine(data);
        var db = engine.Database;
        db.SetSetting("ui.previewText", "Quiet mornings bring sharp, vivid ideas");
        Theme.Apply("Dark", "Butter");
        var w = new MainWindow(engine) { Width = 1400, Height = 840, Left = 40, Top = 40 };
        w.Show();
        w.Width = 1400; w.Height = 840;
        await Wait(1500);
        SelectNav(w, "Editorial");
        await Wait(1500);
        SelectFace(w, f => f.Family == "Crimson Pro" && f.Style == "Regular");
        await Save(w, output, "main-dark.png");

        PreferencesWindow Preferences() => new(db, engine.VaultFolder, _ => Task.FromResult<string?>(null), engine.GooglePreviews, () => { }, engine.Sharing, _ => { },
            () => Task.FromResult<WBFonts.Core.Sharing.SyncReport?>(null), startsAtSignIn: true, setStartsAtSignIn: _ => { }) { Owner = w };
        async Task Tabs(string name, double? width = null, double? height = null, params string[] tabs)
        {
            var preferences = Preferences();
            preferences.Show();
            preferences.Width = width ?? 840; preferences.Height = height ?? 600; // after showing, which puts back the last size
            foreach (var tab in tabs)
            {
                Field<TabItem>(preferences, tab).IsSelected = true;
                await Save(preferences, output, $"preferences-{name}-{tab[3..].ToLowerInvariant()}.png", 600);
            }
            preferences.Close();
        }
        await Tabs("dark", null, null, "TabAppearance", "TabFolder", "TabFonts");
        await Tabs("minimum", 760, 520, "TabAppearance", "TabFolder", "TabFonts");

        // Dialogs block, so each is drawn from a timer while it is open, then closed with nothing chosen.
        async Task Dialog(string name, Action show)
        {
            var done = new TaskCompletionSource();
            _ = Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                await Wait(600);
                var dialog = Application.Current.Windows.OfType<Window>().Last(x => x != w && x.IsVisible);
                await Save(dialog, output, name, 300);
                dialog.Close();
                done.SetResult();
            }, DispatcherPriority.ApplicationIdle);
            show();
            await done.Task;
        }
        await Dialog("dialog-delete.png", () => Dialogs.ChooseDanger(w, "Delete font files", "Delete 3 font files from your font folder?\n\nCrimson Pro Regular, Italic and Bold leave the library, and their files go to the Recycle Bin.", "Delete files"));
        await Dialog("dialog-question.png", () => Msg.Show(w, "This library was made by an older version of WBFonts.\n\nUpdate it now?", "Update library", MessageBoxButton.OKCancel));
        await Dialog("dialog-message.png", () => Msg.Show(w, "The archive could not be read. Nothing was changed.", "Restore from archive", MessageBoxButton.OK, MessageBoxImage.Error));
        await Dialog("dialog-text.png", () => Dialogs.Ask(w, "New set", "Name of the new set", "Spring issue"));

        var toasts = Field<ToastHost>(w, "Toasts");
        toasts.Show("Added 12 fonts to Editorial.");
        await Save(w, output, "toast-news.png", 600);
        toasts.Show("3 fonts could not be added: the files are damaged.", "Some fonts were skipped", warning: true);
        await Save(w, output, "toast-warning.png", 600);
        toasts.Clear();

        w.Width = 960; w.Height = 640;
        await Save(w, output, "main-compact.png");
        w.Width = 1400; w.Height = 840;
        // Preferences puts back the saved look when it closes, so the light look is saved first.
        db.SetSetting(PreferencesWindow.ThemeKey, "Light");
        Theme.Apply("Light", "Butter");
        await Save(w, output, "main-light.png");
        await Tabs("light", null, null, "TabAppearance", "TabFonts");
        await Dialog("dialog-light.png", () => Dialogs.ChooseDanger(w, "Delete font files", "Delete 3 font files from your font folder?", "Delete files"));
        db.SetSetting(PreferencesWindow.ThemeKey, "Dark");
        w.CloseForExit();
    }

    /// <summary>The news on show at the bottom right, or the status bar when there is none.</summary>
    static string News(MainWindow w) => Field<ToastHost>(w, "Toasts").Texts is { } texts && texts.Any() ? string.Join(" | ", texts) : Field<TextBlock>(w, "StatusText").Text;

    /// <summary>An engine that cannot reach this PC's fonts: activation is pretended, and there are no installed or Adobe fonts.</summary>
    static Engine IsolatedEngine(string data) => new(data, new NoLoader(), new NoSession(), Path.Combine(data, "no-adobe"), new NoRegistry());

    sealed class NoLoader : IFontLoader
    {
        public int Add(string activationString) => 1;
        public bool Remove(string activationString) => true;
        public void BroadcastChange() { }
    }

    sealed class NoSession : ISessionMarker
    {
        public bool IsMarked { get; private set; }
        public string? Token => "screenshots";
        public void Mark() => IsMarked = true;
    }

    sealed class NoRegistry : IFontRegistry
    {
        public bool CanWriteMachine => false;
        public IReadOnlyList<(string Name, string File)> Read(bool machine, bool turnedOff) => [];
        public void Write(bool machine, bool turnedOff, string name, string file) { }
        public void Delete(bool machine, bool turnedOff, string name) { }
    }

    // ---- helpers --------------------------------------------------------------

    static async Task Wait(int ms)
    {
        await Task.Delay(ms);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    static async Task Save(Window window, string folder, string name, int settle = 1500)
    {
        await Wait(settle);
        // The update check compares against this tool's version, not WBFonts', so it always finds an "update".
        if (window is MainWindow main) Field<Button>(main, "UpdateButton").Visibility = Visibility.Collapsed;
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Round(window.ActualWidth * Scale), (int)Math.Round(window.ActualHeight * Scale),
            96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(folder, name));
        encoder.Save(file);
        Console.WriteLine($"saved {name} ({bitmap.PixelWidth} x {bitmap.PixelHeight})");
    }

    static void SelectNav(MainWindow w, string title)
    {
        var roots = (IEnumerable<NavNode>)Field<TreeView>(w, "Nav").ItemsSource;
        var path = FindPath(roots, title) ?? throw new InvalidOperationException("No sidebar item " + title);
        foreach (var node in path.SkipLast(1)) node.IsExpanded = true;
        Field<TreeView>(w, "Nav").UpdateLayout();
        path[^1].IsSelected = true;
    }

    static List<NavNode>? FindPath(IEnumerable<NavNode> nodes, string title)
    {
        foreach (var n in nodes)
        {
            if (n.Title == title) return [n];
            if (FindPath(n.Children, title) is { } rest) { rest.Insert(0, n); return rest; }
        }
        return null;
    }

    static IEnumerable<FaceItem> Items(MainWindow w) => Field<ListView>(w, "FaceList").Items.OfType<FaceItem>();

    /// <summary>Scrolls the list so the first matching font is the top row.</summary>
    static void TopOfList(MainWindow w, Func<FaceRow, bool> match)
    {
        var list = Field<ListView>(w, "FaceList");
        list.ScrollIntoView(list.Items[list.Items.Count - 1]);
        list.UpdateLayout();
        list.ScrollIntoView(Items(w).First(f => match(f.Row)));
        list.UpdateLayout();
    }

    static FaceItem SelectFace(MainWindow w, Func<FaceRow, bool> match)
    {
        var list = Field<ListView>(w, "FaceList");
        var item = Items(w).FirstOrDefault(f => match(f.Row)) ?? throw new InvalidOperationException("No matching font in the list");
        list.SelectedItems.Clear();
        list.SelectedItem = item;
        list.ScrollIntoView(item);
        return item;
    }

    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static T Field<T>(object o, string name) => (T)Get(o, name)!;

    static object? Get(object o, string name)
    {
        for (var t = o.GetType(); t is not null; t = t.BaseType)
            if (t.GetField(name, Any) is { } f) return f.GetValue(o);
        throw new MissingFieldException(o.GetType().Name, name);
    }

    static void Call(object o, string name, params object?[] args) =>
        (o.GetType().GetMethod(name, Any) ?? throw new MissingMethodException(o.GetType().Name, name)).Invoke(o, args);
}
