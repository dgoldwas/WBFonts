using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WBFonts.Core.Fonts;

/// <summary>A point on a glyph outline in font units.</summary>
public readonly record struct Pt(double X, double Y);

/// <summary>One segment of a contour: a straight line to <see cref="To"/>, or a cubic curve through C1 and C2.</summary>
public readonly record struct Segment(bool Curve, Pt C1, Pt C2, Pt To);

/// <summary>A glyph's outline as closed contours, with its advance width.</summary>
public sealed class Outline
{
    public double Width { get; set; }
    public List<(Pt Start, List<Segment> Segments)> Contours { get; } = new();
}

/// <summary>
/// A PostScript Type 1 font read from a .pfb or .pfa file: its font dictionary, its private (hinting) values, and its
/// glyphs as outlines. Type 1 charstrings are interpreted here, including subroutines, flex and accented composites
/// (seac); hints are read past but not kept.
/// </summary>
public sealed partial class Type1Font
{
    public string FontName { get; private set; } = "";
    public string FamilyName { get; private set; } = "";
    public string FullName { get; private set; } = "";
    public string Weight { get; private set; } = "";
    public string Notice { get; private set; } = "";
    public string Version { get; private set; } = "";
    public double ItalicAngle { get; private set; }
    public bool IsFixedPitch { get; private set; }
    public double UnderlinePosition { get; private set; } = -100;
    public double UnderlineThickness { get; private set; } = 50;
    public double[] FontMatrix { get; private set; } = { 0.001, 0, 0, 0.001, 0, 0 };
    public double[] FontBBox { get; private set; } = { 0, 0, 0, 0 };
    /// <summary>Glyph name for each code 0–255, from the font's own encoding or StandardEncoding.</summary>
    public string?[] Encoding { get; } = new string?[256];
    public bool UsesStandardEncoding { get; private set; }

    // Private dictionary values kept for the CFF Private DICT (they guide rasterizers even without stem hints).
    public double[] BlueValues { get; private set; } = Array.Empty<double>();
    public double[] OtherBlues { get; private set; } = Array.Empty<double>();
    public double[] FamilyBlues { get; private set; } = Array.Empty<double>();
    public double[] FamilyOtherBlues { get; private set; } = Array.Empty<double>();
    public double? StdHW { get; private set; }
    public double? StdVW { get; private set; }
    public double[] StemSnapH { get; private set; } = Array.Empty<double>();
    public double[] StemSnapV { get; private set; } = Array.Empty<double>();
    public double? BlueScale { get; private set; }
    public double? BlueShift { get; private set; }
    public double? BlueFuzz { get; private set; }
    public bool ForceBold { get; private set; }

    /// <summary>Glyph names in the order the font lists them; .notdef first.</summary>
    public List<string> GlyphOrder { get; } = new();
    private readonly Dictionary<string, byte[]> _charStrings = new(StringComparer.Ordinal);
    private readonly List<byte[]> _subrs = new();
    private int _lenIV = 4;

    public static Type1Font Read(string path) => Parse(File.ReadAllBytes(path));

    public static Type1Font Parse(byte[] data)
    {
        var (clear, encrypted) = SplitFile(data);
        var font = new Type1Font();
        font.ReadPublic(Latin1(clear));
        byte[] priv = Decrypt(encrypted, 55665, 4);
        font.ReadPrivate(priv);
        if (!font._charStrings.ContainsKey(".notdef"))
        {
            font._charStrings[".notdef"] = Array.Empty<byte>();
            font.GlyphOrder.Insert(0, ".notdef");
        }
        else if (font.GlyphOrder[0] != ".notdef")
        {
            font.GlyphOrder.Remove(".notdef");
            font.GlyphOrder.Insert(0, ".notdef");
        }
        return font;
    }

    // ---- file structure ----------------------------------------------------------

    /// <summary>Separates the clear-text part from the eexec-encrypted part, for .pfb (segmented) and .pfa (hex) files.</summary>
    private static (byte[] Clear, byte[] Encrypted) SplitFile(byte[] d)
    {
        if (d.Length > 6 && d[0] == 0x80)
        {
            var clear = new MemoryStream();
            var binary = new MemoryStream();
            int i = 0;
            while (i + 1 < d.Length && d[i] == 0x80 && d[i + 1] != 3)
            {
                int type = d[i + 1];
                int length = BitConverter.ToInt32(d, i + 2);
                if (length < 0 || i + 6 + length > d.Length) throw new FontParseException("The .pfb file is cut short.");
                (type == 1 ? clear : binary).Write(d, i + 6, length);
                i += 6 + length;
            }
            // Some files put the eexec part in an ASCII segment as hex.
            if (binary.Length == 0) return SplitText(clear.ToArray());
            return (clear.ToArray(), binary.ToArray());
        }
        return SplitText(d);
    }

    private static (byte[], byte[]) SplitText(byte[] d)
    {
        string text = Latin1(d);
        int at = text.IndexOf("eexec", StringComparison.Ordinal);
        if (at < 0) throw new FontParseException("This is not a Type 1 font (no eexec section).");
        int start = at + 5;
        while (start < d.Length && d[start] is (byte)'\r' or (byte)'\n' or (byte)' ' or (byte)'\t') start++;
        // .pfa: the encrypted part is hex text; otherwise it is already binary.
        bool hex = true;
        for (int k = start; k < Math.Min(d.Length, start + 4); k++) if (!Uri.IsHexDigit((char)d[k])) hex = false;
        byte[] rest = d[start..];
        if (hex)
        {
            var bytes = new List<byte>(rest.Length / 2);
            int nibble = -1;
            foreach (byte b in rest)
            {
                if (!Uri.IsHexDigit((char)b)) { if (b is (byte)'c' or (byte)'C') break; continue; }
                int v = Convert.ToInt32(((char)b).ToString(), 16);
                if (nibble < 0) nibble = v; else { bytes.Add((byte)(nibble * 16 + v)); nibble = -1; }
            }
            rest = bytes.ToArray();
        }
        return (d[..at], rest);
    }

    private static byte[] Decrypt(byte[] data, ushort key, int skip)
    {
        const ushort c1 = 52845, c2 = 22719;
        ushort r = key;
        var plain = new byte[Math.Max(0, data.Length - skip)];
        for (int i = 0; i < data.Length; i++)
        {
            byte c = data[i];
            byte p = (byte)(c ^ (r >> 8));
            r = (ushort)((c + r) * c1 + c2);
            if (i >= skip) plain[i - skip] = p;
        }
        return plain;
    }

    private static string Latin1(byte[] d) => System.Text.Encoding.Latin1.GetString(d);

    // ---- the public dictionary ------------------------------------------------------

    private void ReadPublic(string t)
    {
        FontName = Name(t, "FontName");
        FamilyName = PsString(t, "FamilyName");
        FullName = PsString(t, "FullName");
        Weight = PsString(t, "Weight");
        Notice = PsString(t, "Notice");
        Version = PsString(t, "version");
        ItalicAngle = Number(t, "ItalicAngle") ?? 0;
        IsFixedPitch = Regex.IsMatch(t, @"/isFixedPitch\s+true");
        UnderlinePosition = Number(t, "UnderlinePosition") ?? -100;
        UnderlineThickness = Number(t, "UnderlineThickness") ?? 50;
        if (NumArray(t, "FontMatrix") is { Length: 6 } m) FontMatrix = m;
        var bbox = Regex.Match(t, @"/FontBBox\s*[\[{]([^\]}]*)[\]}]");
        if (bbox.Success && Numbers(bbox.Groups[1].Value) is { Length: 4 } b) FontBBox = b;

        if (Regex.IsMatch(t, @"/Encoding\s+StandardEncoding\s+def"))
        {
            UsesStandardEncoding = true;
            for (int i = 0; i < 256; i++) Encoding[i] = GlyphNames.StandardEncoding[i];
        }
        else
        {
            foreach (Match e in Regex.Matches(t, @"dup\s+(\d+)\s*/([^\s/\[\]{}()<>%]+)\s+put"))
                if (int.TryParse(e.Groups[1].Value, out int code) && code is >= 0 and < 256) Encoding[code] = e.Groups[2].Value;
        }
    }

    private static string Name(string t, string key) { var m = Regex.Match(t, $@"/{key}\s*/([^\s/\[\]{{}}()<>%]+)"); return m.Success ? m.Groups[1].Value : ""; }

    private static string PsString(string t, string key)
    {
        var m = Regex.Match(t, $@"/{key}\s*\(");
        if (!m.Success) return "";
        // A PostScript string: balanced parentheses, with backslash escapes.
        var sb = new StringBuilder();
        int depth = 1;
        for (int i = m.Index + m.Length; i < t.Length; i++)
        {
            char c = t[i];
            if (c == '\\' && i + 1 < t.Length)
            {
                char n = t[++i];
                if (n is >= '0' and <= '7')
                {
                    int v = n - '0', k = 1;
                    while (k < 3 && i + 1 < t.Length && t[i + 1] is >= '0' and <= '7') { v = v * 8 + (t[++i] - '0'); k++; }
                    sb.Append((char)v);
                }
                else sb.Append(n switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => n });
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')' && --depth == 0) break;
            sb.Append(c);
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static double? Number(string t, string key)
    {
        var m = Regex.Match(t, $@"/{key}\s+(-?[\d.]+(?:[eE]-?\d+)?)");
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static double[]? NumArray(string t, string key)
    {
        var m = Regex.Match(t, $@"/{key}\s*[\[{{]([^\]}}]*)[\]}}]");
        return m.Success ? Numbers(m.Groups[1].Value) : null;
    }

    private static double[] Numbers(string s) => s.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
        .Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN)
        .Where(v => !double.IsNaN(v)).ToArray();

    // ---- the private dictionary: hint values, subroutines and charstrings -------------------

    private void ReadPrivate(byte[] p)
    {
        string t = Latin1(p);
        int subrsAt = t.IndexOf("/Subrs", StringComparison.Ordinal);
        int charsAt = t.IndexOf("/CharStrings", StringComparison.Ordinal);
        if (charsAt < 0) throw new FontParseException("The Type 1 font has no CharStrings.");
        string head = t[..(subrsAt >= 0 ? Math.Min(subrsAt, charsAt) : charsAt)];
        _lenIV = (int)(Number(head, "lenIV") ?? 4);
        BlueValues = NumArray(head, "BlueValues") ?? BlueValues;
        OtherBlues = NumArray(head, "OtherBlues") ?? OtherBlues;
        FamilyBlues = NumArray(head, "FamilyBlues") ?? FamilyBlues;
        FamilyOtherBlues = NumArray(head, "FamilyOtherBlues") ?? FamilyOtherBlues;
        StdHW = NumArray(head, "StdHW") is { Length: > 0 } hw ? hw[0] : null;
        StdVW = NumArray(head, "StdVW") is { Length: > 0 } vw ? vw[0] : null;
        StemSnapH = NumArray(head, "StemSnapH") ?? StemSnapH;
        StemSnapV = NumArray(head, "StemSnapV") ?? StemSnapV;
        BlueScale = Number(head, "BlueScale");
        BlueShift = Number(head, "BlueShift");
        BlueFuzz = Number(head, "BlueFuzz");
        ForceBold = Regex.IsMatch(head, @"/ForceBold\s+true");

        if (subrsAt >= 0 && subrsAt < charsAt)
        {
            // dup <index> <length> RD <bytes> NP
            int i = subrsAt;
            var count = Regex.Match(t[i..Math.Min(t.Length, i + 64)], @"/Subrs\s+(\d+)");
            int n = count.Success ? int.Parse(count.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            for (int k = 0; k < n; k++) _subrs.Add(Array.Empty<byte>());
            var rx = SubrEntry();
            while (true)
            {
                var m = rx.Match(t, i);
                if (!m.Success || m.Index > charsAt) break;
                int index = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int length = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                int start = m.Index + m.Length;
                if (start + length > p.Length) break;
                while (_subrs.Count <= index) _subrs.Add(Array.Empty<byte>());
                _subrs[index] = DecryptCharString(p.AsSpan(start, length).ToArray());
                i = start + length;
            }
        }

        // /name <length> RD <bytes> ND
        int j = charsAt;
        var glyph = GlyphEntry();
        while (true)
        {
            var m = glyph.Match(t, j);
            if (!m.Success) break;
            string name = m.Groups[1].Value;
            int length = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            int start = m.Index + m.Length;
            if (start + length > p.Length) break;
            if (!_charStrings.ContainsKey(name)) GlyphOrder.Add(name);
            _charStrings[name] = DecryptCharString(p.AsSpan(start, length).ToArray());
            j = start + length;
        }
        if (_charStrings.Count == 0) throw new FontParseException("The Type 1 font has no glyphs.");
    }

    [GeneratedRegex(@"dup\s+(\d+)\s+(\d+)\s+(?:RD|-\|) ")] private static partial Regex SubrEntry();
    [GeneratedRegex(@"/([^\s/\[\]{}()<>%]+)\s+(\d+)\s+(?:RD|-\|) ")] private static partial Regex GlyphEntry();

    private byte[] DecryptCharString(byte[] b) => _lenIV < 0 ? b : Decrypt(b, 4330, _lenIV);

    public bool HasGlyph(string name) => _charStrings.ContainsKey(name);

    // ---- charstring interpretation -----------------------------------------------------

    /// <summary>The glyph's outline in font units, with its advance width.</summary>
    public Outline GetOutline(string name)
    {
        var outline = new Outline();
        var run = new Interpreter(this, outline);
        if (_charStrings.TryGetValue(name, out var cs)) run.Run(cs, 0, 0, isBase: true);
        run.Finish();
        return outline;
    }

    private sealed class Interpreter(Type1Font font, Outline outline)
    {
        private readonly List<double> _stack = new();
        private double _x, _y, _sbx;
        private double _offX, _offY;
        private bool _open, _flexing;
        private readonly List<Pt> _flex = new();
        private Pt _start;
        private List<Segment>? _segments;
        private int _depth;

        public void Run(byte[] cs, double offX, double offY, bool isBase)
        {
            if (++_depth > 32) throw new FontParseException("Type 1 subroutines nest too deeply.");
            try { Execute(cs, offX, offY, isBase); }
            finally { _depth--; }
        }

        public void Finish() => Close();

        private void Close()
        {
            if (_open && _segments is { Count: > 0 }) outline.Contours.Add((_start, _segments));
            _open = false;
            _segments = null;
        }

        private void MoveTo(double x, double y)
        {
            Close();
            _x = x; _y = y;
            _start = new Pt(_x, _y);
            _segments = new List<Segment>();
            _open = true;
        }

        private void EnsureOpen() { if (!_open) MoveTo(_x, _y); }

        private void LineTo(double x, double y)
        {
            EnsureOpen();
            _x = x; _y = y;
            _segments!.Add(new Segment(false, default, default, new Pt(x, y)));
        }

        private void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
        {
            EnsureOpen();
            _x = x3; _y = y3;
            _segments!.Add(new Segment(true, new Pt(x1, y1), new Pt(x2, y2), new Pt(x3, y3)));
        }

        private double Pop() { if (_stack.Count == 0) return 0; double v = _stack[^1]; _stack.RemoveAt(_stack.Count - 1); return v; }
        private double Arg(int countFromEnd, int index) => _stack.Count >= countFromEnd ? _stack[_stack.Count - countFromEnd + index] : 0;

        private bool Execute(byte[] cs, double offX, double offY, bool isBase)
        {
            int i = 0;
            while (i < cs.Length)
            {
                int b = cs[i++];
                if (b >= 32)
                {
                    if (b <= 246) _stack.Add(b - 139);
                    else if (b <= 250) _stack.Add((b - 247) * 256 + cs[i++] + 108);
                    else if (b <= 254) _stack.Add(-(b - 251) * 256 - cs[i++] - 108);
                    else { _stack.Add(BitConverter.ToInt32(new[] { cs[i + 3], cs[i + 2], cs[i + 1], cs[i] }, 0)); i += 4; }
                    continue;
                }
                switch (b)
                {
                    case 13: // hsbw
                    {
                        double sbx = Arg(2, 0), wx = Arg(2, 1);
                        _sbx = sbx;
                        if (isBase) outline.Width = wx;
                        _x = sbx + offX; _y = offY;
                        _stack.Clear();
                        break;
                    }
                    case 21: // rmoveto
                    {
                        double dx = Arg(2, 0), dy = Arg(2, 1);
                        _stack.Clear();
                        if (_flexing) { _x += dx; _y += dy; _flex.Add(new Pt(_x, _y)); }
                        else MoveTo(_x + dx, _y + dy);
                        break;
                    }
                    case 22: // hmoveto
                    {
                        double dx = Arg(1, 0); _stack.Clear();
                        if (_flexing) { _x += dx; _flex.Add(new Pt(_x, _y)); } else MoveTo(_x + dx, _y);
                        break;
                    }
                    case 4: // vmoveto
                    {
                        double dy = Arg(1, 0); _stack.Clear();
                        if (_flexing) { _y += dy; _flex.Add(new Pt(_x, _y)); } else MoveTo(_x, _y + dy);
                        break;
                    }
                    case 5: { double dx = Arg(2, 0), dy = Arg(2, 1); _stack.Clear(); LineTo(_x + dx, _y + dy); break; }
                    case 6: { double dx = Arg(1, 0); _stack.Clear(); LineTo(_x + dx, _y); break; }
                    case 7: { double dy = Arg(1, 0); _stack.Clear(); LineTo(_x, _y + dy); break; }
                    case 8: // rrcurveto
                    {
                        double a = Arg(6, 0), c = Arg(6, 1), d = Arg(6, 2), e = Arg(6, 3), f = Arg(6, 4), g = Arg(6, 5);
                        _stack.Clear();
                        double x1 = _x + a, y1 = _y + c, x2 = x1 + d, y2 = y1 + e;
                        CurveTo(x1, y1, x2, y2, x2 + f, y2 + g);
                        break;
                    }
                    case 30: // vhcurveto dy1 dx2 dy2 dx3
                    {
                        double a = Arg(4, 0), c = Arg(4, 1), d = Arg(4, 2), e = Arg(4, 3);
                        _stack.Clear();
                        double x1 = _x, y1 = _y + a, x2 = x1 + c, y2 = y1 + d;
                        CurveTo(x1, y1, x2, y2, x2 + e, y2);
                        break;
                    }
                    case 31: // hvcurveto dx1 dx2 dy2 dy3
                    {
                        double a = Arg(4, 0), c = Arg(4, 1), d = Arg(4, 2), e = Arg(4, 3);
                        _stack.Clear();
                        double x1 = _x + a, y1 = _y, x2 = x1 + c, y2 = y1 + d;
                        CurveTo(x1, y1, x2, y2, x2, y2 + e);
                        break;
                    }
                    case 9: _stack.Clear(); Close(); break; // closepath (the current point stays where it is)
                    case 10: // callsubr
                    {
                        int index = (int)Pop();
                        if (index >= 0 && index < font._subrs.Count && !Execute(font._subrs[index], offX, offY, isBase)) return false;
                        break;
                    }
                    case 11: return true; // return
                    case 14: _stack.Clear(); Close(); return false; // endchar
                    case 1: case 3: _stack.Clear(); break; // hstem, vstem: hints are not kept
                    case 12:
                    {
                        int esc = cs[i++];
                        switch (esc)
                        {
                            case 0: case 1: case 2: _stack.Clear(); break; // dotsection, vstem3, hstem3
                            case 6: // seac: an accented letter built from a base and an accent of StandardEncoding
                            {
                                double asb = Arg(5, 0), adx = Arg(5, 1), ady = Arg(5, 2);
                                int bchar = (int)Arg(5, 3), achar = (int)Arg(5, 4);
                                _stack.Clear();
                                Close();
                                string? baseName = bchar is >= 0 and < 256 ? GlyphNames.StandardEncoding[bchar] : null;
                                string? accentName = achar is >= 0 and < 256 ? GlyphNames.StandardEncoding[achar] : null;
                                double sbx = _sbx;
                                if (baseName is not null && font._charStrings.TryGetValue(baseName, out var bcs)) Run(bcs, offX, offY, isBase: false);
                                Close();
                                if (accentName is not null && font._charStrings.TryGetValue(accentName, out var acs))
                                    Run(acs, offX + adx + sbx - asb, offY + ady, isBase: false);
                                Close();
                                return false;
                            }
                            case 7: // sbw
                            {
                                double sbx = Arg(4, 0), sby = Arg(4, 1), wx = Arg(4, 2);
                                _sbx = sbx;
                                if (isBase) outline.Width = wx;
                                _x = sbx + offX; _y = sby + offY;
                                _stack.Clear();
                                break;
                            }
                            case 12: { double den = Pop(), num = Pop(); _stack.Add(den == 0 ? 0 : num / den); break; } // div
                            case 16: // callothersubr
                            {
                                int which = (int)Pop();
                                int nArgs = (int)Pop();
                                if (which == 1 && nArgs == 0) { _flexing = true; _flex.Clear(); }
                                else if (which == 0 && nArgs == 3)
                                {
                                    double fy = Pop(), fx = Pop(); Pop();
                                    _flexing = false;
                                    // The first point is the reference point; the next six make two curves.
                                    if (_flex.Count >= 7)
                                    {
                                        var q = _flex;
                                        int s = q.Count - 6;
                                        CurveTo(q[s].X, q[s].Y, q[s + 1].X, q[s + 1].Y, q[s + 2].X, q[s + 2].Y);
                                        CurveTo(q[s + 3].X, q[s + 3].Y, q[s + 4].X, q[s + 4].Y, q[s + 5].X, q[s + 5].Y);
                                    }
                                    _flex.Clear();
                                    _stack.Add(fx); _stack.Add(fy); // read back by "pop pop setcurrentpoint"
                                }
                                // Others (hint replacement, counters): the arguments stay for the following pop/callsubr.
                                break;
                            }
                            case 17: break; // pop: what callothersubr left is already on the stack
                            case 33: // setcurrentpoint
                            {
                                double y = Pop(), x = Pop();
                                _x = x + offX; _y = y + offY;
                                _stack.Clear();
                                break;
                            }
                            default: _stack.Clear(); break;
                        }
                        break;
                    }
                    default: _stack.Clear(); break;
                }
            }
            return true;
        }
    }
}
