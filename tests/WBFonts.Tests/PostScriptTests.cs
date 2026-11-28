using WBFonts.Core.Activation;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;

namespace WBFonts.Tests;

public class Type1ConversionTests
{
    [Fact]
    public void Reads_outlines_subroutines_and_accented_composites()
    {
        using var t = new TestEngine();
        var font = Type1Font.Read(TestType1.Write(t.Fonts, "TEST.PFB", "TestSans-Regular", "Test Sans"));

        Assert.Equal("TestSans-Regular", font.FontName);
        Assert.Equal(".notdef", font.GlyphOrder[0]);
        var a = font.GetOutline("A");
        Assert.Equal(600, a.Width);
        Assert.Equal(new Type1Converter.Box(50, 0, 550, 700), Type1Converter.Bounds(a));
        // seac: the base where it is, the accent moved by adx + sbx - asb = 250 + 50 - 100.
        Assert.Equal(new Type1Converter.Box(50, 0, 550, 850), Type1Converter.Bounds(font.GetOutline("Aacute")));
        Assert.Equal(2, font.GetOutline("Aacute").Contours.Count);
        // The subroutine draws the B's first side.
        Assert.Equal(new Type1Converter.Box(40, 0, 520, 600), Type1Converter.Bounds(font.GetOutline("B")));
        // Curves bulge to their true extremes, not to their control points.
        var o = Type1Converter.Bounds(font.GetOutline("O"))!.Value;
        Assert.Equal(30, o.XMin, 3); Assert.Equal(610, o.XMax, 3); Assert.Equal(580, o.YMax, 3);
        Assert.Null(Type1Converter.Bounds(font.GetOutline("space")));
    }

    [Fact]
    public void Converts_to_an_OpenType_font_Windows_names_and_kerning_included()
    {
        using var t = new TestEngine();
        string pfb = TestType1.Write(t.Fonts, "TESTBD.PFB", "TestSans-Bold", "Test Sans", "Bold", pfmWeight: 700);

        var result = Type1Converter.Convert(pfb);
        var face = Assert.Single(FontReader.ReadBytes(result.Data, "converted.otf"));

        Assert.Equal(FontFormat.OpenTypePS, face.Format);
        Assert.Equal("TestSans-Bold", face.PostScriptName);
        Assert.Equal("Test Sans Bold", face.FullName);
        Assert.Equal(700, face.Weight);
        Assert.Equal(7, face.GlyphCount);
        // Bold is one of the four styles that share the family name: Windows shows it as the Bold of "Test Sans".
        Assert.Equal(("Test Sans", "Bold"), (result.Family, result.Style));
        Assert.Equal(1, result.KerningPairs);
    }
}

public class Type1NamingTests
{
    [Theory]
    // PostScript name, family, Weight entry, PFM weight → Windows family and style, weight class
    [InlineData("TestSans-Bold", "Test Sans", "Bold", 400, "Test Sans", "Bold", 700)]          // a PFM that says 400 (as Badhouse's did)
    [InlineData("TestSans-Light", "Test Sans", "Light", 300, "Test Sans Light", "Regular", 300)]
    [InlineData("TestSans-Black", "Test Sans", "Black", 900, "Test Sans Black", "Regular", 900)]
    [InlineData("TestSans-Regular", "Test Sans", "Regular", 400, "Test Sans", "Regular", 400)]
    public void Windows_names_follow_the_regular_italic_bold_rule(string ps, string family, string weight, int pfmWeight,
        string winFamily, string winStyle, int weightClass)
    {
        using var t = new TestEngine();
        string pfb = TestType1.Write(t.Fonts, ps + ".PFB", ps, family, weight, pfmWeight);
        var result = Type1Converter.Convert(pfb);
        var face = Assert.Single(FontReader.ReadBytes(result.Data, "converted.otf"));
        Assert.Equal((winFamily, winStyle), (result.Family, result.Style));
        Assert.Equal(weightClass, face.Weight);
        Assert.Equal(ps, face.PostScriptName); // documents refer to this; it never changes
    }
}

public class PostScriptCleanUpTests
{
    [Fact]
    public void A_PostScript_font_with_a_TrueType_twin_is_retired_and_the_twin_takes_its_place()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = t.Engine.EnsureDefaultLibrary();
        string pfb = TestType1.Write(t.Fonts, "TEST.PFB", "TestSans-Regular", "Test Sans");
        string other = Path.Combine(t.Root, "modern");
        TestFont.Write(other, "TestSans.ttf", "Test Sans", "Regular", psName: "TestSans-Regular");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts, other }, copyToVault: false);
        var ps = db.GetFaces(new FaceQuery()).Single(f => f.Format == FontFormat.PostScriptType1);
        var twin = db.GetFaces(new FaceQuery()).Single(f => f.Format != FontFormat.PostScriptType1);
        var set = db.CreateSet(lib.Id, "Book");
        db.AddFacesToSet(set.Id, new[] { ps.Id });
        db.AddTag(new[] { ps.Id }, "body");
        t.Engine.Activation.Activate(new[] { ps.Id }, ActivationMode.Temporary);

        var plan = t.Engine.PostScript.Plan();
        Assert.Equal(twin.Id, Assert.Single(plan.Twins).Twin.Id);
        Assert.Empty(plan.ToConvert);

        var result = t.Engine.PostScript.Run(plan, convert: true);

        Assert.Equal(1, result.Retired);
        Assert.False(File.Exists(pfb));
        Assert.True(File.Exists(Path.Combine(result.BackupFolder!, pfb.Replace(":", "").TrimStart('\\'))));
        Assert.True(File.Exists(Path.Combine(result.BackupFolder!, "manifest.json")));
        Assert.Null(db.GetFace(ps.Id));
        Assert.Equal(twin.Id, Assert.Single(db.GetFaces(new FaceQuery { SetId = set.Id })).Id);   // the twin is in the set now
        Assert.Contains("body", db.GetTagsForFace(twin.Id));
        Assert.True(db.GetFace(twin.Id)!.IsActive);                                                 // and active in its place
    }

    [Fact]
    public void A_PostScript_font_without_a_twin_is_converted_in_its_own_folder()
    {
        using var t = new TestEngine();
        var db = t.Engine.Database;
        var lib = t.Engine.EnsureDefaultLibrary();
        string pfb = TestType1.Write(t.Fonts, "TEST.PFB", "TestSans-Regular", "Test Sans");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);
        var ps = Assert.Single(db.GetFaces(new FaceQuery()));
        var set = db.CreateSet(lib.Id, "Book");
        db.AddFacesToSet(set.Id, new[] { ps.Id });
        db.SetFavorite(new[] { ps.Id }, true);

        var plan = t.Engine.PostScript.Plan();
        Assert.Empty(plan.Twins);
        var result = t.Engine.PostScript.Run(plan, convert: true);

        Assert.Equal(1, result.Converted);
        Assert.Empty(result.Failed);
        string otf = Path.Combine(t.Fonts, "TestSans-Regular.otf");
        Assert.True(File.Exists(otf));
        Assert.False(File.Exists(pfb));
        var face = Assert.Single(db.GetFaces(new FaceQuery { LibraryId = lib.Id }));
        Assert.Equal(FontFormat.OpenTypePS, face.Format);
        Assert.Equal(otf, face.FilePath);
        Assert.True(face.Favorite);
        Assert.Equal(face.Id, Assert.Single(db.GetFaces(new FaceQuery { SetId = set.Id })).Id);
    }

    [Fact]
    public void Only_converts_when_asked()
    {
        using var t = new TestEngine();
        var lib = t.Engine.EnsureDefaultLibrary();
        string pfb = TestType1.Write(t.Fonts, "TEST.PFB", "TestSans-Regular", "Test Sans");
        t.Engine.Library.Import(lib.Id, new[] { t.Fonts }, copyToVault: false);

        var result = t.Engine.PostScript.Run(t.Engine.PostScript.Plan(), convert: false);

        Assert.Equal((0, 0), (result.Retired, result.Converted));
        Assert.True(File.Exists(pfb));
        Assert.Null(result.BackupFolder);
    }
}
