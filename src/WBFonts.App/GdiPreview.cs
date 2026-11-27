using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WBFonts.App;

/// <summary>
/// Draws sample text through GDI for fonts WPF cannot open itself: PostScript Type 1 fonts and the
/// extension-less files Adobe Creative Cloud keeps. The font is loaded privately into this process
/// only (FR_PRIVATE | FR_NOT_ENUM), so nothing changes for other applications and nothing is copied.
/// </summary>
internal static class GdiPreview
{
    private const uint FR_PRIVATE = 0x10, FR_NOT_ENUM = 0x20;
    private const int TRANSPARENT = 1, ANTIALIASED_QUALITY = 4, DEFAULT_CHARSET = 1;
    private const uint WHITENESS = 0x00FF0062;

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int AddFontResourceExW(string name, uint flags, IntPtr reserved);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
        uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool GetTextExtentPoint32W(IntPtr hdc, string text, int length, out SIZE size);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern int GetTextFaceW(IntPtr hdc, int count, [Out] char[] name);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern bool TextOutW(IntPtr hdc, int x, int y, string text, int length);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(IntPtr hdc, uint color);
    [DllImport("gdi32.dll")] private static extern bool PatBlt(IntPtr hdc, int x, int y, int w, int h, uint rop);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    private static readonly Dictionary<string, bool> LoadedFonts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, BitmapSource?> Cache = new(StringComparer.Ordinal);
    private static readonly LinkedList<string> CacheOrder = new();
    private const int CacheLimit = 300;
    private static readonly object Gate = new();

    /// <summary>Returns the text drawn in the font as a transparent bitmap, or null when GDI cannot use the font.</summary>
    public static BitmapSource? Render(string activationString, string family, int weight, bool italic, string text, double sizeDip, double pixelsPerDip, Color ink)
    {
        if (activationString.Length == 0 || family.Length == 0 || text.Length == 0) return null;
        string key = $"{activationString}|{family}|{weight}|{italic}|{sizeDip}|{pixelsPerDip}|{ink}|{text}";
        lock (Gate) // the similarity index draws from its own thread
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
            BitmapSource? result = null;
            try { result = Draw(activationString, family, weight, italic, text, sizeDip, pixelsPerDip, ink); }
            catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException or OverflowException) { }
            Cache[key] = result;
            CacheOrder.AddLast(key);
            while (CacheOrder.Count > CacheLimit) { Cache.Remove(CacheOrder.First!.Value); CacheOrder.RemoveFirst(); }
            return result;
        }
    }

    private static BitmapSource? Draw(string activationString, string family, int weight, bool italic, string text, double sizeDip, double pixelsPerDip, Color ink)
    {
        if (!LoadedFonts.TryGetValue(activationString, out bool loaded))
            LoadedFonts[activationString] = loaded = AddFontResourceExW(activationString, FR_PRIVATE | FR_NOT_ENUM, IntPtr.Zero) > 0;
        if (!loaded) return null;
        if (text.Length > 200) text = text[..200];

        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr font = IntPtr.Zero, oldFont = IntPtr.Zero, bitmap = IntPtr.Zero, oldBitmap = IntPtr.Zero;
        try
        {
            // The name GDI knows a font by is not always the family name (Type 1 fonts take theirs from the
            // metrics file), so try each candidate and keep the first that GDI resolves to exactly that name.
            // If none resolves, GDI would substitute another font and the picture would be a lie: show nothing.
            foreach (string candidate in family.Split('|', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string face = candidate.Length > 31 ? candidate[..31] : candidate;
                IntPtr attempt = CreateFontW(-(int)Math.Round(sizeDip * pixelsPerDip), 0, 0, 0, weight, italic ? 1u : 0u, 0, 0, DEFAULT_CHARSET, 0, 0,
                    ANTIALIASED_QUALITY, 0, face);
                IntPtr previous = SelectObject(dc, attempt);
                if (oldFont == IntPtr.Zero) oldFont = previous;
                var actual = new char[64];
                int n = GetTextFaceW(dc, actual.Length, actual);
                if (new string(actual, 0, Math.Max(0, n - 1)).Equals(face, StringComparison.OrdinalIgnoreCase)) { font = attempt; break; }
                SelectObject(dc, oldFont);
                DeleteObject(attempt);
            }
            if (font == IntPtr.Zero) return null;
            if (!GetTextExtentPoint32W(dc, text, text.Length, out SIZE size) || size.cx <= 0 || size.cy <= 0) return null;
            int width = Math.Min(size.cx + (int)(sizeDip * pixelsPerDip * 0.4), 6000), height = size.cy;

            var header = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
            bitmap = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero) return null;
            oldBitmap = SelectObject(dc, bitmap);
            PatBlt(dc, 0, 0, width, height, WHITENESS);
            SetBkMode(dc, TRANSPARENT);
            SetTextColor(dc, 0);
            TextOutW(dc, 0, 0, text, text.Length);
            GdiFlush();

            // Black-on-white coverage becomes the alpha of a premultiplied image in the ink colour.
            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int alpha = 255 - (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;
                pixels[i] = (byte)(ink.B * alpha / 255);
                pixels[i + 1] = (byte)(ink.G * alpha / 255);
                pixels[i + 2] = (byte)(ink.R * alpha / 255);
                pixels[i + 3] = (byte)alpha;
            }
            var source = BitmapSource.Create(width, height, 96 * pixelsPerDip, 96 * pixelsPerDip, PixelFormats.Pbgra32, null, pixels, width * 4);
            source.Freeze();
            return source;
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) SelectObject(dc, oldBitmap);
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (oldFont != IntPtr.Zero) SelectObject(dc, oldFont);
            if (font != IntPtr.Zero) DeleteObject(font);
            DeleteDC(dc);
        }
    }
}
