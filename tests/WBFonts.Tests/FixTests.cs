using System.Buffers.Binary;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;
using Xunit;

namespace WBFonts.Tests;

public class FontRewriterTests
{
    private static uint Sum(byte[] d)
    {
        uint sum = 0;
        for (int i = 0; i < d.Length; i += 4)
        {
            uint v = 0;
            for (int k = 0; k < 4; k++) v = (v << 8) | (i + k < d.Length ? d[i + k] : 0u);
            sum += v;
        }
        return sum;
    }

    [Fact]
    public void Rewriting_changes_the_names_and_flags_and_keeps_the_outlines()
    {
        byte[] font = TestFont.Build("Badhouse Light", "Regular", "Badhouse-Light", weight: 300, filler: 7);
        byte[] fixedFont = FontRewriter.Rewrite(font, 0, new FontEdit { Family = "Badhouse", Style = "Light Italic", Italic = true, Width = 3 });
        var f = FontReader.ReadBytes(fixedFont, "x.ttf").Single();
        Assert.Equal("Badhouse", f.Family);
        Assert.Equal("Light Italic", f.Style);
        Assert.Equal("Badhouse Light", f.GdiFamily); // Windows names: a weight other than Regular/Bold is its own family
        Assert.Equal("Badhouse Light Italic", f.FullName);
        Assert.Equal("Badhouse-Light", f.PostScriptName); // unchanged unless asked
        Assert.True(f.IsItalic);
        Assert.Equal(300, f.Weight);
        Assert.Equal(3, f.Width);
        Assert.Equal("Test Foundry", f.Foundry);
        Assert.Equal(FontReader.ReadBytes(font, "x.ttf")[0].GlyphCount, f.GlyphCount);

        // The whole file sums to the magic number, and every table's checksum is right.
        Assert.Equal(0xB1B0AFBAu, Sum(fixedFont));
        var sfnt = FontRewriter.Parse(fixedFont);
        Assert.Equal(new byte[] { 7, 0, 0, 0 }, sfnt.Faces[0].Tables["glyf"]);
        int n = BinaryPrimitives.ReadUInt16BigEndian(fixedFont.AsSpan(4));
        for (int i = 0; i < n; i++)
        {
            int rec = 12 + i * 16;
            string tag = System.Text.Encoding.ASCII.GetString(fixedFont, rec, 4);
            var data = sfnt.Faces[0].Tables[tag].ToArray();
            if (tag == "head") Array.Clear(data, 8, 4);
            Assert.Equal(Sum(data), BinaryPrimitives.ReadUInt32BigEndian(fixedFont.AsSpan(rec + 4)));
        }
    }

    [Theory]
    [InlineData("Badhouse", "Bold", false, "Badhouse", "Bold", true)]
    [InlineData("Badhouse", "Bold Italic", true, "Badhouse", "Bold Italic", true)]
    [InlineData("Badhouse", "Italic", true, "Badhouse", "Italic", false)]
    [InlineData("Badhouse", "Regular", false, "Badhouse", "Regular", false)]
    [InlineData("Badhouse", "Semibold Condensed", false, "Badhouse Semibold Condensed", "Regular", false)]
    public void Windows_names_follow_the_four_style_rule(string family, string style, bool italic, string winFamily, string winStyle, bool bold)
    {
        var n = FontNaming.Derive(family, style, italic, null);
        Assert.Equal((winFamily, winStyle, bold), (n.Family, n.Style, n.Bold));
    }

    [Fact]
    public void Bold_sets_the_bold_flags()
    {
        byte[] font = TestFont.Build("Badhouse Bold", "Regular", "Badhouse-Bold", weight: 700);
        byte[] fixedFont = FontRewriter.Rewrite(font, 0, new FontEdit { Family = "Badhouse", Style = "Bold" });
        var os2 = FontRewriter.Parse(fixedFont).Faces[0].Tables["OS/2"];
        var head = FontRewriter.Parse(fixedFont).Faces[0].Tables["head"];
        Assert.Equal(0x20, BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(62)) & 0x61);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(44)) & 3);
        var f = FontReader.ReadBytes(fixedFont, "x.ttf")[0];
        Assert.Equal(("Badhouse", "Bold", "Badhouse"), (f.Family, f.Style, f.GdiFamily));
    }

    [Fact]
    public void The_PostScript_name_changes_only_when_asked()
    {
        byte[] font = TestFont.Build("Wrong Name", "Regular", "WrongName-Regular");
        var f = FontReader.ReadBytes(FontRewriter.Rewrite(font, 0, new FontEdit { Family = "Right Name", ChangePostScriptName = true }), "x.ttf")[0];
        Assert.Equal("RightName-Regular", f.PostScriptName);
        Assert.Equal("Right Name", f.FullName);
    }

    [Fact]
    public void Classification_is_recorded_in_the_font()
    {
        byte[] font = TestFont.Build("Plain", "Regular");
        var os2 = FontRewriter.Parse(FontRewriter.Rewrite(font, 0, new FontEdit { Classification = "Slab serif" })).Faces[0].Tables["OS/2"];
        Assert.Equal(5, os2[30]);       // sFamilyClass: clarendon/slab serifs
        Assert.Equal(2, os2[32]);       // PANOSE: Latin text
        Assert.Equal(5, os2[33]);       // PANOSE serif style: square
    }

    [Fact]
    public void One_face_of_a_collection_changes_and_the_others_stay()
    {
        byte[] ttc = Collection(TestFont.Build("Duo", "Regular", "Duo-Regular"), TestFont.Build("Duo Wrong", "Regular", "Duo-Bold", weight: 700));
        var before = FontReader.ReadBytes(ttc, "x.ttc");
        byte[] fixedFont = FontRewriter.Rewrite(ttc, 1, new FontEdit { Family = "Duo", Style = "Bold" });
        var after = FontReader.ReadBytes(fixedFont, "x.ttc");
        Assert.Equal(2, after.Count);
        Assert.Equal(before[0].Fingerprint, after[0].Fingerprint);
        Assert.Equal(("Duo", "Bold"), (after[1].Family, after[1].Style));
    }

    [Fact]
    public void A_digital_signature_is_dropped()
    {
        var sfnt = FontRewriter.Parse(TestFont.Build("Signed"));
        sfnt.Faces[0].Tables["DSIG"] = new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 };
        byte[] signed = FontRewriter.Build(0x00010000, sfnt.Faces[0].Tables);
        var result = FontRewriter.Parse(FontRewriter.Rewrite(signed, 0, new FontEdit { Style = "Book" }));
        Assert.False(result.Faces[0].Tables.ContainsKey("DSIG"));
    }

    [Theory]
    [InlineData("Badhouse", "Badhouse Light", "Regular", "Light")]
    [InlineData("Badhouse", "Badhouse Light", "Italic", "Light Italic")]
    [InlineData("Badhouse", "Badhouse Light", "Light Italic", "Light Italic")]
    [InlineData("Badhouse", "Other", "Bold", "Bold")]
    public void Styles_come_from_the_old_family_name(string target, string family, string style, string expected) =>
        Assert.Equal(expected, FaceFixes.SuggestStyle(target, family, style));

    [Theory]
    [InlineData(2, "2 Extra Condensed · Compressed")]
    [InlineData(5, "5 Normal")]
    [InlineData(7, "7 Expanded · Extended, Wide")]
    public void Widths_list_their_other_names(int width, string label) => Assert.Equal(label, FaceFixes.WidthLabel(width));

    /// <summary>A two-face TrueType collection whose faces share nothing.</summary>
    internal static byte[] Collection(params byte[][] fonts)
    {
        var faces = fonts.Select(f => FontRewriter.Parse(f).Faces[0]).ToList();
        int header = 12 + 4 * faces.Count, at = header;
        var dirAt = new List<int>();
        foreach (var f in faces) { dirAt.Add(at); at += 12 + 16 * f.Tables.Count; }
        var body = new List<(byte[] Data, int At)>();
        var file = new MemoryStream();
        var bytes = new byte[at];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 0x74746366);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), (uint)faces.Count);
        int data = at;
        for (int i = 0; i < faces.Count; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12 + 4 * i), (uint)dirAt[i]);
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(dirAt[i]), 0x00010000);
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(dirAt[i] + 4), (ushort)faces[i].Tables.Count);
            int k = 0;
            foreach (var (tag, t) in faces[i].Tables)
            {
                int rec = dirAt[i] + 12 + 16 * k++;
                System.Text.Encoding.ASCII.GetBytes(tag).CopyTo(bytes, rec);
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(rec + 8), (uint)data);
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(rec + 12), (uint)t.Length);
                body.Add((t, data));
                data += (t.Length + 3) & ~3;
            }
        }
        var result = new byte[data];
        bytes.CopyTo(result, 0);
        foreach (var (d, offset) in body) d.CopyTo(result, offset);
        return result;
    }
}

public class FontFixServiceTests
{
    private static (TestEngine T, long Library) Setup()
    {
        var t = new TestEngine();
        return (t, t.Engine.EnsureDefaultLibrary().Id);
    }

    [Fact]
    public void Correcting_a_vault_font_rewrites_and_moves_it_and_keeps_the_original()
    {
        var (t, lib) = Setup();
        using var _ = t;
        var db = t.Engine.Database;
        TestFont.Write(t.Fonts, "a.ttf", "Badhouse Light", "Regular", "Badhouse-Light");
        TestFont.Write(t.Fonts, "b.ttf", "Badhouse", "Regular", "Badhouse-Regular");
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: true);
        var light = db.FindByPostScriptName("Badhouse-Light").Single();
        db.AddTag(new[] { light.Id }, "Body");
        db.SetFavorite(new[] { light.Id }, true);
        t.Engine.Activation.Activate(new[] { light.Id }, ActivationMode.Permanent);
        string oldPath = light.FilePath;

        var plan = t.Engine.Fixes.Plan(new[] { light.Id }, new FontEdit { Family = "Badhouse" });
        Assert.Equal("Light", plan.Files.Single().Fixes.Single().Edit.Style); // taken from the old family name
        var result = t.Engine.Fixes.Run(plan);
        Assert.Equal(1, result.Corrected);
        Assert.Empty(result.Failed);

        var now = db.GetFace(light.Id)!;
        Assert.Equal(("Badhouse", "Light", "Badhouse-Light"), (now.Family, now.Style, now.PostScriptName));
        Assert.True(now.Corrected && now.Favorite);
        Assert.Contains("Body", db.GetTagsForFace(light.Id));
        Assert.Equal(ActivationMode.Permanent, now.Activation);
        Assert.NotEqual(oldPath, now.FilePath);
        Assert.False(File.Exists(oldPath));
        Assert.Equal("Badhouse", FontReader.ReadFile(now.FilePath)[0].Family);
        Assert.Contains(t.Loader.Loaded.Keys, k => k.Contains(Path.GetFileName(now.FilePath)));
        Assert.Equal(2, db.GetCounts().Faces);
        Assert.Equal(1, db.GetCounts().Families);
        Assert.Single(db.GetFaces(new FaceQuery { CorrectedOnly = true }));

        // Adding the uncorrected font again is "already there".
        var again = t.Engine.Library.Import(lib, new[] { Path.Combine(t.Fonts, "a.ttf") }, copyToVault: true);
        Assert.Equal(1, again.AlreadyPresent);

        // Put it back.
        var restored = t.Engine.Fixes.RestoreOriginals(new[] { light.Id });
        Assert.Equal(1, restored.Corrected);
        var back = db.GetFace(light.Id)!;
        Assert.Equal(("Badhouse Light", "Regular", false), (back.Family, back.Style, back.Corrected));
        Assert.Equal(File.ReadAllBytes(Path.Combine(t.Fonts, "a.ttf")), File.ReadAllBytes(back.FilePath));
        Assert.Equal(ActivationMode.Permanent, back.Activation);
    }

    [Fact]
    public void A_font_kept_in_place_moves_with_its_family_folder()
    {
        var (t, lib) = Setup();
        using var _ = t;
        string folder = Path.Combine(t.Fonts, "Badhouse Light");
        TestFont.Write(folder, "Badhouse-Light.ttf", "Badhouse Light", "Regular", "Badhouse-Light");
        t.Engine.Library.Import(lib, new[] { folder }, copyToVault: false);
        var face = t.Engine.Database.FindByPostScriptName("Badhouse-Light").Single();

        var result = t.Engine.Fixes.Run(t.Engine.Fixes.Plan(new[] { face.Id }, new FontEdit { Family = "Badhouse", ChangePostScriptName = true }));
        Assert.Empty(result.Failed);
        var now = t.Engine.Database.GetFace(face.Id)!;
        Assert.Equal(Path.Combine(t.Fonts, "Badhouse", "Badhouse-Light.ttf"), now.FilePath);
        Assert.Equal("Badhouse-Light", now.PostScriptName); // the derived name happens to be the same
        Assert.False(Directory.Exists(folder)); // the emptied folder goes
        Assert.True(Directory.EnumerateFiles(t.Engine.Fixes.OriginalsRoot, "*.ttf", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void Documents_still_find_a_font_by_its_name_before_correction()
    {
        var (t, lib) = Setup();
        using var _ = t;
        TestFont.Write(t.Fonts, "a.ttf", "Wrong Family", "Regular", "WrongFamily-Regular");
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: true);
        var face = t.Engine.Database.FindByPostScriptName("WrongFamily-Regular").Single();
        t.Engine.Fixes.Run(t.Engine.Fixes.Plan(new[] { face.Id }, new FontEdit { Family = "Right Family", ChangePostScriptName = true }));

        var byOldPs = t.Engine.Finder.Find(new[] { new DocumentFont("WrongFamily-Regular", null, null) }).Single();
        Assert.Equal(face.Id, byOldPs.Face?.Id);
        Assert.Equal("RightFamily-Regular", byOldPs.Face?.PostScriptName);
        var byOldName = t.Engine.Finder.Find(new[] { new DocumentFont(null, "Wrong Family", "Regular") }).Single();
        Assert.Equal(face.Id, byOldName.Face?.Id);
        var byNewName = t.Engine.Finder.Find(new[] { new DocumentFont("RightFamily-Regular", null, null) }).Single();
        Assert.Equal(face.Id, byNewName.Face?.Id);
    }

    [Fact]
    public void Fonts_that_are_not_the_users_are_refused()
    {
        var (t, lib) = Setup();
        using var _ = t;
        var db = t.Engine.Database;
        var system = db.GetOrCreateServiceLibrary(LibraryKind.System, "Windows");
        string win = TestFont.Write(Path.Combine(t.Root, "win"), "w.ttf", "Window Sans");
        db.AddFile(system.Id, FontReader.ReadFile(win), StorageKind.System, ActivationMode.External);
        TestType1.Write(Path.Combine(t.Root, "ps"), "old.pfb", "OldFace-Regular", "Old Face");
        t.Engine.Library.Import(lib, new[] { Path.Combine(t.Root, "ps") }, copyToVault: false);
        TestFont.Write(t.Fonts, "x.ttf", "Taken", "Regular", "Taken-Regular");
        TestFont.Write(t.Fonts, "y.ttf", "Other", "Regular", "Other-Regular");
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: true);

        var ids = db.GetFaces(new FaceQuery()).Where(f => f.PostScriptName != "Taken-Regular").Select(f => f.Id).ToList();
        var plan = t.Engine.Fixes.Plan(ids, new FontEdit { Family = "Taken", ChangePostScriptName = true });
        Assert.Contains(plan.Refused, r => r.Reason.Contains("Windows font"));
        Assert.Contains(plan.Refused, r => r.Reason.Contains("PostScript Type 1"));
        Assert.Contains(plan.Refused, r => r.Reason.Contains("already called Taken-Regular"));
        Assert.Empty(plan.Files);
    }

    [Fact]
    public void A_file_that_cannot_be_written_is_left_as_it_was()
    {
        var (t, lib) = Setup();
        using var _ = t;
        TestFont.Write(t.Fonts, "a.ttf", "Locked", "Regular", "Locked-Regular");
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: false);
        var face = t.Engine.Database.FindByPostScriptName("Locked-Regular").Single();
        var plan = t.Engine.Fixes.Plan(new[] { face.Id }, new FontEdit { Style = "Book" }, new FixOptions { MoveFiles = false });
        FixResult result;
        using (File.Open(face.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read)) result = t.Engine.Fixes.Run(plan);
        Assert.Single(result.Failed);
        var now = t.Engine.Database.GetFace(face.Id)!;
        Assert.Equal(("Regular", false), (now.Style, now.Corrected));
        Assert.Equal("Regular", FontReader.ReadFile(face.FilePath)[0].Style);
    }

    [Fact]
    public void A_hand_set_classification_survives_the_font_being_read_again()
    {
        var (t, lib) = Setup();
        using var _ = t;
        var db = t.Engine.Database;
        TestFont.Write(t.Fonts, "a.ttf", "Mystery", "Regular");
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: true);
        var face = db.GetFaces(new FaceQuery()).Single();
        db.SetClassification(new[] { face.Id }, "Slab serif");
        t.Engine.Library.Remove(new[] { face.Id });
        t.Engine.Library.Import(lib, new[] { t.Fonts }, copyToVault: true);
        var again = db.GetFaces(new FaceQuery()).Single();
        Assert.Equal("Slab serif", again.Classification);

        t.Engine.Fixes.Run(t.Engine.Fixes.Plan(new[] { again.Id }, new FontEdit { Style = "Book" }));
        Assert.Equal("Slab serif", db.GetFace(again.Id)!.Classification);
    }

    [Fact]
    public void Opening_an_older_catalogue_adds_the_corrected_fonts_smart_set()
    {
        using var t = new TestEngine();
        string file = Path.Combine(t.Root, "old.wbfonts");
        using (var db = new Database(file))
        {
            using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file};Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM smart_set WHERE name='Corrected fonts'; DROP TABLE file_original; PRAGMA user_version=4;";
            cmd.ExecuteNonQuery();
        }
        using (var db = new Database(file))
        {
            Assert.Single(db.GetSmartSets(), s => s.Name == "Corrected fonts" && s.Query.CorrectedOnly);
            Assert.Empty(db.GetFaces(new FaceQuery { CorrectedOnly = true }));
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }
}
