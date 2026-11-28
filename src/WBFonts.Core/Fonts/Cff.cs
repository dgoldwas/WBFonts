using System.Globalization;
using System.Text;

namespace WBFonts.Core.Fonts;

/// <summary>
/// Writes a CFF (Compact Font Format) table: one font with Type 2 charstrings built from outlines. No subroutines and
/// no stem hints; the Private DICT keeps the Type 1 font's blue zones and standard stems.
/// </summary>
internal static class Cff
{
    public static byte[] Build(Type1Font font, string psName, string fullName, string familyName, string weight,
        List<Outline> outlines, List<string> glyphNames, (double XMin, double YMin, double XMax, double YMax) box)
    {
        // Strings: CFF has 391 predefined strings; everything here goes in the String INDEX after them.
        var strings = new List<string>();
        int Sid(string s) { int i = strings.IndexOf(s); if (i < 0) { strings.Add(s); i = strings.Count - 1; } return 391 + i; }

        var charStrings = outlines.Select(CharString).ToList();
        var charset = new List<byte> { 0 }; // format 0
        foreach (string name in glyphNames.Skip(1)) { int sid = Sid(name); charset.Add((byte)(sid >> 8)); charset.Add((byte)sid); }

        var privateDict = PrivateDict(font);

        // The Top DICT holds offsets to things after it, so it is built with fixed-size (5-byte) offsets and then measured.
        byte[] TopDict(int charsetOffset, int charStringsOffset, int privateOffset)
        {
            var d = new Dict();
            if (font.Version.Length > 0) d.Op(0, Sid(font.Version));
            if (font.Notice.Length > 0) d.Op(1, Sid(font.Notice));
            d.Op(2, Sid(fullName));
            d.Op(3, Sid(familyName));
            if (weight.Length > 0) d.Op(4, Sid(weight));
            if (font.IsFixedPitch) d.Op(0x0C01, 1);
            if (font.ItalicAngle != 0) d.Op(0x0C02, font.ItalicAngle);
            d.Op(0x0C03, font.UnderlinePosition);
            d.Op(0x0C04, font.UnderlineThickness);
            if (Math.Abs(font.FontMatrix[0] - 0.001) > 1e-9 || font.FontMatrix.Skip(1).Take(2).Any(v => v != 0) || Math.Abs(font.FontMatrix[3] - 0.001) > 1e-9)
                d.Op(0x0C07, font.FontMatrix);
            d.Op(5, Math.Floor(box.XMin), Math.Floor(box.YMin), Math.Ceiling(box.XMax), Math.Ceiling(box.YMax));
            d.OpFixed(15, charsetOffset);
            d.OpFixed(17, charStringsOffset);
            d.OpFixed(18, privateDict.Length, privateOffset);
            return d.ToArray();
        }

        // Every string is registered by the first pass, so the String INDEX is final after it.
        byte[] header = { 1, 0, 4, 4 };
        byte[] nameIndex = Index(new[] { Encoding.ASCII.GetBytes(psName) });
        byte[] topProbe = Index(new[] { TopDict(0, 0, 0) });
        byte[] stringIndex = Index(strings.Select(s => Encoding.Latin1.GetBytes(s)).ToList());
        byte[] globalSubrs = Index(Array.Empty<byte[]>());
        int charsetOffset = header.Length + nameIndex.Length + topProbe.Length + stringIndex.Length + globalSubrs.Length;
        byte[] charStringsIndex = Index(charStrings);
        int charStringsOffset = charsetOffset + charset.Count;
        int privateOffset = charStringsOffset + charStringsIndex.Length;
        byte[] topIndex = Index(new[] { TopDict(charsetOffset, charStringsOffset, privateOffset) });
        if (topIndex.Length != topProbe.Length) throw new InvalidOperationException("CFF Top DICT changed size between passes.");

        var all = new MemoryStream();
        foreach (var part in new[] { header, nameIndex, topIndex, stringIndex, globalSubrs, charset.ToArray(), charStringsIndex, privateDict }) all.Write(part);
        return all.ToArray();
    }

    private static byte[] PrivateDict(Type1Font f)
    {
        var d = new Dict();
        void Deltas(int op, double[] values) { if (values.Length > 0 && values.Length % 2 == 0) d.Op(op, ToDeltas(values)); }
        Deltas(6, f.BlueValues);
        Deltas(7, f.OtherBlues);
        Deltas(8, f.FamilyBlues);
        Deltas(9, f.FamilyOtherBlues);
        if (f.StdHW is double hw) d.Op(10, hw);
        if (f.StdVW is double vw) d.Op(11, vw);
        if (f.BlueScale is double bs) d.Op(0x0C09, bs);
        if (f.BlueShift is double bsh) d.Op(0x0C0A, bsh);
        if (f.BlueFuzz is double bf) d.Op(0x0C0B, bf);
        if (f.StemSnapH.Length > 0) d.Op(0x0C0C, ToDeltas(f.StemSnapH));
        if (f.StemSnapV.Length > 0) d.Op(0x0C0D, ToDeltas(f.StemSnapV));
        if (f.ForceBold) d.Op(0x0C0E, 1);
        d.Op(20, 0); // defaultWidthX
        d.Op(21, 0); // nominalWidthX: every charstring states its width in full
        return d.ToArray();
    }

    private static double[] ToDeltas(double[] v)
    {
        var r = new double[v.Length];
        for (int i = 0; i < v.Length; i++) r[i] = i == 0 ? v[0] : v[i] - v[i - 1];
        return r;
    }

    // ---- Type 2 charstrings -----------------------------------------------------------------

    /// <summary>A Type 2 charstring: the width (when not zero), each contour as rmoveto then rlineto/rrcurveto runs, endchar.</summary>
    private static byte[] CharString(Outline o)
    {
        var b = new List<byte>();
        var args = new List<double>();
        bool widthDone = false;
        double cx = 0, cy = 0;
        void Flush(int op)
        {
            if (!widthDone)
            {
                if (Math.Abs(o.Width) > 1e-9) args.Insert(0, o.Width);
                widthDone = true;
            }
            foreach (double a in args) Number(b, a);
            if (op >= 0) b.Add((byte)op);
            args.Clear();
        }
        foreach (var (start, segments) in o.Contours)
        {
            args.Add(start.X - cx); args.Add(start.Y - cy);
            cx = start.X; cy = start.Y;
            Flush(21); // rmoveto
            int i = 0;
            while (i < segments.Count)
            {
                bool curve = segments[i].Curve;
                // Runs of the same kind share one operator, keeping under the 48-argument stack limit.
                int per = curve ? 6 : 2;
                while (i < segments.Count && segments[i].Curve == curve && args.Count + per <= 48)
                {
                    var s = segments[i++];
                    if (curve)
                    {
                        args.Add(s.C1.X - cx); args.Add(s.C1.Y - cy);
                        args.Add(s.C2.X - s.C1.X); args.Add(s.C2.Y - s.C1.Y);
                        args.Add(s.To.X - s.C2.X); args.Add(s.To.Y - s.C2.Y);
                    }
                    else { args.Add(s.To.X - cx); args.Add(s.To.Y - cy); }
                    cx = s.To.X; cy = s.To.Y;
                }
                Flush(curve ? 8 : 5);
            }
        }
        Flush(14); // endchar (with the width, for a glyph with no contours)
        return b.ToArray();
    }

    private static void Number(List<byte> b, double v)
    {
        if (Math.Abs(v - Math.Round(v)) < 1e-6 && Math.Abs(v) <= 32767)
        {
            int i = (int)Math.Round(v);
            if (i is >= -107 and <= 107) b.Add((byte)(i + 139));
            else if (i is >= 108 and <= 1131) { i -= 108; b.Add((byte)(247 + (i >> 8))); b.Add((byte)i); }
            else if (i is >= -1131 and <= -108) { i = -i - 108; b.Add((byte)(251 + (i >> 8))); b.Add((byte)i); }
            else { b.Add(28); b.Add((byte)(i >> 8)); b.Add((byte)i); }
        }
        else
        {
            int f = (int)Math.Round(v * 65536); // 16.16 fixed
            b.Add(255); b.Add((byte)(f >> 24)); b.Add((byte)(f >> 16)); b.Add((byte)(f >> 8)); b.Add((byte)f);
        }
    }

    // ---- INDEX and DICT ----------------------------------------------------------------------

    private static byte[] Index(IReadOnlyList<byte[]> items)
    {
        if (items.Count == 0) return new byte[] { 0, 0 };
        int total = items.Sum(i => i.Length) + 1;
        int offSize = total < 0x100 ? 1 : total < 0x10000 ? 2 : total < 0x1000000 ? 3 : 4;
        var b = new MemoryStream();
        b.WriteByte((byte)(items.Count >> 8)); b.WriteByte((byte)items.Count); b.WriteByte((byte)offSize);
        void Offset(int o) { for (int k = offSize - 1; k >= 0; k--) b.WriteByte((byte)(o >> (8 * k))); }
        int at = 1;
        Offset(at);
        foreach (var i in items) { at += i.Length; Offset(at); }
        foreach (var i in items) b.Write(i);
        return b.ToArray();
    }

    private sealed class Dict
    {
        private readonly List<byte> _b = new();

        public void Op(int op, params double[] operands)
        {
            foreach (double v in operands) Operand(v);
            Operator(op);
        }

        /// <summary>Integers as 5-byte values, so offsets can be filled in later without changing the DICT's size.</summary>
        public void OpFixed(int op, params int[] operands)
        {
            foreach (int v in operands) { _b.Add(29); _b.Add((byte)(v >> 24)); _b.Add((byte)(v >> 16)); _b.Add((byte)(v >> 8)); _b.Add((byte)v); }
            Operator(op);
        }

        private void Operator(int op)
        {
            if (op > 0xFF) { _b.Add(12); _b.Add((byte)(op & 0xFF)); } else _b.Add((byte)op);
        }

        private void Operand(double v)
        {
            if (Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < 1e9)
            {
                int i = (int)Math.Round(v);
                if (i is >= -107 and <= 107) _b.Add((byte)(i + 139));
                else if (i is >= 108 and <= 1131) { i -= 108; _b.Add((byte)(247 + (i >> 8))); _b.Add((byte)i); }
                else if (i is >= -1131 and <= -108) { i = -i - 108; _b.Add((byte)(251 + (i >> 8))); _b.Add((byte)i); }
                else if (i is >= -32768 and <= 32767) { _b.Add(28); _b.Add((byte)(i >> 8)); _b.Add((byte)i); }
                else { _b.Add(29); _b.Add((byte)(i >> 24)); _b.Add((byte)(i >> 16)); _b.Add((byte)(i >> 8)); _b.Add((byte)i); }
                return;
            }
            // A real number: nibbles 0–9, a=., b=E, c=E-, e=minus, f=end.
            string s = v.ToString("0.##########", CultureInfo.InvariantCulture);
            if (s.Contains('E')) s = v.ToString("R", CultureInfo.InvariantCulture);
            var nibbles = new List<int>();
            for (int k = 0; k < s.Length; k++)
            {
                char c = s[k];
                if (c is >= '0' and <= '9') nibbles.Add(c - '0');
                else if (c == '.') nibbles.Add(0xA);
                else if (c == '-') nibbles.Add(0xE);
                else if (c is 'E' or 'e')
                {
                    if (k + 1 < s.Length && s[k + 1] == '-') { nibbles.Add(0xC); k++; }
                    else { nibbles.Add(0xB); if (k + 1 < s.Length && s[k + 1] == '+') k++; }
                }
            }
            nibbles.Add(0xF);
            if (nibbles.Count % 2 == 1) nibbles.Add(0xF);
            _b.Add(30);
            for (int k = 0; k < nibbles.Count; k += 2) _b.Add((byte)((nibbles[k] << 4) | nibbles[k + 1]));
        }

        public byte[] ToArray() => _b.ToArray();
    }
}
