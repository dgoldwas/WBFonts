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
    private static readonly object Gate = new(); // the cache
    private static readonly object DrawGate = new(); // GDI and the loaded-font list, one drawing at a time

    /// <summary>Returns the text drawn in the font as a transparent bitmap, or null when GDI cannot use the font.</summary>
    public static BitmapSource? Render(string activationString, string family, int weight, bool italic, string text, double sizeDip, double pixelsPerDip, Color ink)
    {
        if (activationString.Length == 0 || family.Length == 0 || text.Length == 0) return null;
        string key = KeyFor(activationString, family, weight, italic, text, sizeDip, pixelsPerDip, ink);
        if (TryGetCached(key, out var cached)) return cached;
        BitmapSource? result = null;
        lock (DrawGate) // previews draw on a background thread, and the similarity index on its own
        {
            if (TryGetCached(key, out cached)) return cached; // drawn while this waited
            try { result = Draw(activationString, family, weight, italic, text, sizeDip, pixelsPerDip, ink); }
            catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException or OverflowException) { }
            lock (Gate)
            {
                Cache[key] = result;
                CacheOrder.AddLast(key);
                while (CacheOrder.Count > CacheLimit) { Cache.Remove(CacheOrder.First!.Value); CacheOrder.RemoveFirst(); }
            }
        }
        return result;
    }

    public static string KeyFor(string activationString, string family, int weight, bool italic, string text, double sizeDip, double pixelsPerDip, Color ink) =>
        $"{activationString}|{family}|{weight}|{italic}|{sizeDip}|{pixelsPerDip}|{ink}|{text}";

    /// <summary>True with the picture (null when GDI cannot draw the font) when it has been drawn already. Never waits for a drawing.</summary>
    public static bool TryGetCached(string key, out BitmapSource? image)
    {
        lock (Gate) return Cache.TryGetValue(key, out image);
    }

    private static BitmapSource? Draw(string activationString, string family, int weight, bool italic, string text, double sizeDip, double pixelsPerDip, Color ink)
    {
        if (!LoadedFonts.TryGetValue(activationString, out bool loaded))
            LoadedFonts[activationString] = loaded = AddFontResourceExW(activationString, FR_PRIVATE | FR_NOT_ENUM, IntPtr.Zero) > 0;
        if (!loaded) return null;
        if (text.Length > 200) text = text[..200];

        // GDI often draws these fonts without smoothing (their hinting asks for none at small sizes), which leaves hard
        // stair-stepped edges. So the text is drawn several times larger and each block of pixels averaged into one:
        // true coverage in both directions, whatever GDI does at the larger size. Large samples need less help.
        double pixels0 = sizeDip * pixelsPerDip;
        int scale = pixels0 <= 96 ? 3 : 2;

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
                IntPtr attempt = CreateFontW(-(int)Math.Round(pixels0 * scale), 0, 0, 0, weight, italic ? 1u : 0u, 0, 0, DEFAULT_CHARSET, 0, 0,
                    ANTIALIASED_QUALITY, 0, face); // where GDI does smooth at the larger size, stem weights stay even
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
            int width = Math.Min((size.cx + (int)(pixels0 * scale * 0.4) + scale - 1) / scale, 6000), height = (size.cy + scale - 1) / scale;
            int bigWidth = width * scale, bigHeight = height * scale;

            var header = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = bigWidth, biHeight = -bigHeight, biPlanes = 1, biBitCount = 32 };
            bitmap = CreateDIBSection(dc, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero) return null;
            oldBitmap = SelectObject(dc, bitmap);
            PatBlt(dc, 0, 0, bigWidth, bigHeight, WHITENESS);
            SetBkMode(dc, TRANSPARENT);
            SetTextColor(dc, 0);
            TextOutW(dc, 0, 0, text, text.Length);
            GdiFlush();

            // Black-on-white coverage, averaged over each block, becomes the alpha of a premultiplied image in the ink colour.
            var big = new byte[bigWidth * bigHeight * 4];
            Marshal.Copy(bits, big, 0, big.Length);
            var pixels = new byte[width * height * 4];
            int samples = scale * scale;
            // Averaged coverage is linear, and blended as it is the strokes look thin and faint (most of all light text on a
            // dark background), so it is lifted the way WPF's own text is: more for light ink than for dark.
            double luminance = (0.2126 * ink.R + 0.7152 * ink.G + 0.0722 * ink.B) / 255;
            double lift = 1 / (1.2 + 0.5 * luminance);
            var curve = new byte[256];
            for (int a = 0; a < 256; a++) curve[a] = (byte)Math.Round(255 * Math.Pow(a / 255.0, lift));
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int sum = 0;
                    for (int dy = 0; dy < scale; dy++)
                    {
                        int row = ((y * scale + dy) * bigWidth + x * scale) * 4;
                        for (int dx = 0; dx < scale; dx++, row += 4) sum += big[row]; // grey text on white: one channel says it all
                    }
                    int alpha = curve[255 - (sum + samples / 2) / samples];
                    int i = (y * width + x) * 4;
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
