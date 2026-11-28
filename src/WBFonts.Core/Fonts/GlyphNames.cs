using System.Globalization;

namespace WBFonts.Core.Fonts;

/// <summary>
/// PostScript glyph names: Adobe StandardEncoding (which Type 1 accented composites refer to by code), and the Unicode
/// values of the names Latin text fonts use, following the Adobe Glyph List.
/// </summary>
public static class GlyphNames
{
    public static readonly string?[] StandardEncoding = BuildStandard();

    private static string?[] BuildStandard()
    {
        var e = new string?[256];
        string ascii = "space exclam quotedbl numbersign dollar percent ampersand quoteright parenleft parenright asterisk plus comma hyphen period slash " +
                       "zero one two three four five six seven eight nine colon semicolon less equal greater question at " +
                       "A B C D E F G H I J K L M N O P Q R S T U V W X Y Z bracketleft backslash bracketright asciicircum underscore quoteleft " +
                       "a b c d e f g h i j k l m n o p q r s t u v w x y z braceleft bar braceright asciitilde";
        var names = ascii.Split(' ');
        for (int i = 0; i < names.Length; i++) e[32 + i] = names[i];
        void Set(int code, string name) => e[code] = name;
        Set(161, "exclamdown"); Set(162, "cent"); Set(163, "sterling"); Set(164, "fraction"); Set(165, "yen"); Set(166, "florin");
        Set(167, "section"); Set(168, "currency"); Set(169, "quotesingle"); Set(170, "quotedblleft"); Set(171, "guillemotleft");
        Set(172, "guilsinglleft"); Set(173, "guilsinglright"); Set(174, "fi"); Set(175, "fl"); Set(177, "endash"); Set(178, "dagger");
        Set(179, "daggerdbl"); Set(180, "periodcentered"); Set(182, "paragraph"); Set(183, "bullet"); Set(184, "quotesinglbase");
        Set(185, "quotedblbase"); Set(186, "quotedblright"); Set(187, "guillemotright"); Set(188, "ellipsis"); Set(189, "perthousand");
        Set(191, "questiondown"); Set(193, "grave"); Set(194, "acute"); Set(195, "circumflex"); Set(196, "tilde"); Set(197, "macron");
        Set(198, "breve"); Set(199, "dotaccent"); Set(200, "dieresis"); Set(202, "ring"); Set(203, "cedilla"); Set(205, "hungarumlaut");
        Set(206, "ogonek"); Set(207, "caron"); Set(208, "emdash"); Set(225, "AE"); Set(227, "ordfeminine"); Set(232, "Lslash");
        Set(233, "Oslash"); Set(234, "OE"); Set(235, "ordmasculine"); Set(241, "ae"); Set(245, "dotlessi"); Set(248, "lslash");
        Set(249, "oslash"); Set(250, "oe"); Set(251, "germandbls");
        return e;
    }

    private static readonly Dictionary<string, int> Unicode = BuildUnicode();

    private static Dictionary<string, int> BuildUnicode()
    {
        var u = new Dictionary<string, int>(StringComparer.Ordinal);
        // Printable ASCII by StandardEncoding name, except where the Adobe Glyph List differs.
        for (int c = 32; c < 127; c++) if (StandardEncoding[c] is { } n) u[n] = c;
        u["quoteright"] = 0x2019; u["quoteleft"] = 0x2018; u["quotesingle"] = 0x27; u["grave"] = 0x60;
        string latin1 = "nbspace exclamdown cent sterling currency yen brokenbar section dieresis copyright ordfeminine guillemotleft logicalnot " +
                        "sfthyphen registered macron degree plusminus twosuperior threesuperior acute mu paragraph periodcentered cedilla " +
                        "onesuperior ordmasculine guillemotright onequarter onehalf threequarters questiondown " +
                        "Agrave Aacute Acircumflex Atilde Adieresis Aring AE Ccedilla Egrave Eacute Ecircumflex Edieresis Igrave Iacute Icircumflex Idieresis " +
                        "Eth Ntilde Ograve Oacute Ocircumflex Otilde Odieresis multiply Oslash Ugrave Uacute Ucircumflex Udieresis Yacute Thorn germandbls " +
                        "agrave aacute acircumflex atilde adieresis aring ae ccedilla egrave eacute ecircumflex edieresis igrave iacute icircumflex idieresis " +
                        "eth ntilde ograve oacute ocircumflex otilde odieresis divide oslash ugrave uacute ucircumflex udieresis yacute thorn ydieresis";
        var l1 = latin1.Split(' ');
        for (int i = 0; i < l1.Length; i++) u[l1[i]] = 0xA0 + i;
        u["mu"] = 0x00B5;
        (string, int)[] more =
        {
            ("Euro", 0x20AC), ("quotesinglbase", 0x201A), ("florin", 0x0192), ("quotedblbase", 0x201E), ("ellipsis", 0x2026),
            ("dagger", 0x2020), ("daggerdbl", 0x2021), ("circumflex", 0x02C6), ("perthousand", 0x2030), ("Scaron", 0x0160),
            ("guilsinglleft", 0x2039), ("OE", 0x0152), ("Zcaron", 0x017D), ("quotedblleft", 0x201C), ("quotedblright", 0x201D),
            ("bullet", 0x2022), ("endash", 0x2013), ("emdash", 0x2014), ("tilde", 0x02DC), ("trademark", 0x2122), ("scaron", 0x0161),
            ("guilsinglright", 0x203A), ("oe", 0x0153), ("zcaron", 0x017E), ("Ydieresis", 0x0178),
            ("fi", 0xFB01), ("fl", 0xFB02), ("fraction", 0x2044), ("dotlessi", 0x0131), ("Lslash", 0x0141), ("lslash", 0x0142),
            ("breve", 0x02D8), ("dotaccent", 0x02D9), ("ring", 0x02DA), ("ogonek", 0x02DB), ("caron", 0x02C7), ("hungarumlaut", 0x02DD),
            ("minus", 0x2212), ("notequal", 0x2260), ("lessequal", 0x2264), ("greaterequal", 0x2265), ("infinity", 0x221E),
            ("partialdiff", 0x2202), ("summation", 0x2211), ("product", 0x220F), ("pi", 0x03C0), ("integral", 0x222B),
            ("Omega", 0x2126), ("radical", 0x221A), ("approxequal", 0x2248), ("Delta", 0x2206), ("lozenge", 0x25CA),
            ("Abreve", 0x0102), ("abreve", 0x0103), ("Aogonek", 0x0104), ("aogonek", 0x0105), ("Cacute", 0x0106), ("cacute", 0x0107),
            ("Ccaron", 0x010C), ("ccaron", 0x010D), ("Dcaron", 0x010E), ("dcaron", 0x010F), ("Dcroat", 0x0110), ("dcroat", 0x0111),
            ("Eogonek", 0x0118), ("eogonek", 0x0119), ("Ecaron", 0x011A), ("ecaron", 0x011B), ("Gbreve", 0x011E), ("gbreve", 0x011F),
            ("Idotaccent", 0x0130), ("Lacute", 0x0139), ("lacute", 0x013A), ("Lcaron", 0x013D), ("lcaron", 0x013E),
            ("Nacute", 0x0143), ("nacute", 0x0144), ("Ncaron", 0x0147), ("ncaron", 0x0148), ("Ohungarumlaut", 0x0150),
            ("ohungarumlaut", 0x0151), ("Racute", 0x0154), ("racute", 0x0155), ("Rcaron", 0x0158), ("rcaron", 0x0159),
            ("Sacute", 0x015A), ("sacute", 0x015B), ("Scedilla", 0x015E), ("scedilla", 0x015F), ("Tcommaaccent", 0x0162),
            ("tcommaaccent", 0x0163), ("Tcaron", 0x0164), ("tcaron", 0x0165), ("Uring", 0x016E), ("uring", 0x016F),
            ("Uhungarumlaut", 0x0170), ("uhungarumlaut", 0x0171), ("Zacute", 0x0179), ("zacute", 0x017A), ("Zdotaccent", 0x017B),
            ("zdotaccent", 0x017C), ("Amacron", 0x0100), ("amacron", 0x0101), ("Emacron", 0x0112), ("emacron", 0x0113),
            ("Imacron", 0x012A), ("imacron", 0x012B), ("Omacron", 0x014C), ("omacron", 0x014D), ("Umacron", 0x016A), ("umacron", 0x016B),
            ("Iogonek", 0x012E), ("iogonek", 0x012F), ("Uogonek", 0x0172), ("uogonek", 0x0173), ("Edotaccent", 0x0116), ("edotaccent", 0x0117),
            ("Gcommaaccent", 0x0122), ("gcommaaccent", 0x0123), ("Kcommaaccent", 0x0136), ("kcommaaccent", 0x0137),
            ("Lcommaaccent", 0x013B), ("lcommaaccent", 0x013C), ("Ncommaaccent", 0x0145), ("ncommaaccent", 0x0146),
            ("Rcommaaccent", 0x0156), ("rcommaaccent", 0x0157), ("Scommaaccent", 0x0218), ("scommaaccent", 0x0219),
            ("commaaccent", 0xF6C3), ("onesuperior", 0xB9), ("asciicircum", 0x5E), ("asciitilde", 0x7E), ("hyphen", 0x2D),
        };
        foreach (var (n, c) in more) u[n] = c;
        return u;
    }

    /// <summary>The Unicode value a glyph name stands for, or null; understands uniXXXX and uXXXX[XX] names.</summary>
    public static int? ToUnicode(string name)
    {
        if (Unicode.TryGetValue(name, out int c)) return c;
        if (name.Length == 7 && name.StartsWith("uni", StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(3), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out c)) return c;
        if (name.Length is >= 5 and <= 7 && name[0] == 'u' && int.TryParse(name.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out c)
            && c <= 0x10FFFF) return c;
        return null;
    }

    /// <summary>Windows code page 1252, which PFM kerning pairs are numbered by.</summary>
    public static int FromWinAnsi(int code)
    {
        if (code is < 0x80 or >= 0xA0) return code;
        int[] high = { 0x20AC, 0, 0x201A, 0x0192, 0x201E, 0x2026, 0x2020, 0x2021, 0x02C6, 0x2030, 0x0160, 0x2039, 0x0152, 0, 0x017D, 0,
                       0, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2013, 0x2014, 0x02DC, 0x2122, 0x0161, 0x203A, 0x0153, 0, 0x017E, 0x0178 };
        return high[code - 0x80];
    }
}
