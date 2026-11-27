namespace WBFonts.Core.Fonts;

/// <summary>
/// Compares fonts by the look of a few telling letters. Each letter's ink is cropped to its bounding
/// box and reduced to a small coverage grid, with its proportions kept alongside, so the comparison
/// sees weight, contrast, serifs and letter structure rather than size or position. The drawing itself
/// is done by the application; this class only reduces and compares.
/// </summary>
public static class ShapeMatcher
{
    /// <summary>Letters chosen because they differ most between designs.</summary>
    public const string Characters = "HOEanegs";
    public const int Cell = 12;
    /// <summary>Bytes per letter: the grid, then width-to-height ratio, then height relative to the capital H.</summary>
    public const int PerCharacter = Cell * Cell + 2;
    public const int Length = 8 * PerCharacter;
    private const byte InkThreshold = 40;

    /// <summary>The height of the ink in a coverage bitmap, or 0 when it is blank.</summary>
    public static int InkHeight(ReadOnlySpan<byte> coverage, int width, int height) =>
        Bounds(coverage, width, height, out _, out int top, out _, out int bottom) ? bottom - top + 1 : 0;

    private static bool Bounds(ReadOnlySpan<byte> c, int width, int height, out int left, out int top, out int right, out int bottom)
    {
        left = width; top = height; right = -1; bottom = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (c[y * width + x] >= InkThreshold)
                {
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
        return right >= left && bottom >= top;
    }

    /// <summary>
    /// Reduces one letter's coverage bitmap (0 = empty, 255 = full ink) into <paramref name="destination"/>,
    /// which must hold <see cref="PerCharacter"/> bytes. Returns false, leaving zeros, when the bitmap is blank.
    /// </summary>
    public static bool Encode(ReadOnlySpan<byte> coverage, int width, int height, double capitalHeight, Span<byte> destination)
    {
        destination[..PerCharacter].Clear();
        if (!Bounds(coverage, width, height, out int left, out int top, out int right, out int bottom)) return false;
        int inkW = right - left + 1, inkH = bottom - top + 1;
        for (int cy = 0; cy < Cell; cy++)
        {
            int y0 = top + cy * inkH / Cell, y1 = Math.Max(y0 + 1, top + (cy + 1) * inkH / Cell);
            for (int cx = 0; cx < Cell; cx++)
            {
                int x0 = left + cx * inkW / Cell, x1 = Math.Max(x0 + 1, left + (cx + 1) * inkW / Cell);
                int sum = 0, n = 0;
                for (int y = y0; y < y1 && y <= bottom; y++)
                    for (int x = x0; x < x1 && x <= right; x++) { sum += coverage[y * width + x]; n++; }
                destination[cy * Cell + cx] = (byte)(n == 0 ? 0 : sum / n);
            }
        }
        destination[Cell * Cell] = (byte)Math.Clamp(inkW * 96.0 / inkH, 1, 255);
        destination[Cell * Cell + 1] = (byte)Math.Clamp(capitalHeight <= 0 ? 160 : inkH * 160.0 / capitalHeight, 1, 255);
        return true;
    }

    /// <summary>How different two fonts look: 0 is identical, larger is less alike.</summary>
    public static double Distance(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length != Length || b.Length != Length) return double.MaxValue;
        double total = 0;
        for (int ch = 0; ch < Characters.Length; ch++)
        {
            var x = a.Slice(ch * PerCharacter, PerCharacter);
            var y = b.Slice(ch * PerCharacter, PerCharacter);
            bool hasX = x[Cell * Cell] != 0, hasY = y[Cell * Cell] != 0;
            if (!hasX || !hasY) { total += hasX == hasY ? 0 : 0.5; continue; } // a letter only one font has counts against the pair
            int cells = 0;
            for (int i = 0; i < Cell * Cell; i++) cells += Math.Abs(x[i] - y[i]);
            double proportions = (Math.Abs(x[Cell * Cell] - y[Cell * Cell]) + Math.Abs(x[Cell * Cell + 1] - y[Cell * Cell + 1])) / 255.0;
            total += cells / (Cell * Cell * 255.0) + 0.5 * proportions;
        }
        return total / Characters.Length;
    }

    /// <summary>The faces most like <paramref name="target"/>, closest first, leaving out faces with no features.</summary>
    public static IReadOnlyList<(long FaceId, double Distance)> Rank(byte[] target, IReadOnlyDictionary<long, byte[]> all, int top, long? exclude = null) =>
        all.Where(kv => kv.Value.Length == Length && kv.Key != exclude)
           .Select(kv => (kv.Key, Distance(target, kv.Value)))
           .OrderBy(x => x.Item2).ThenBy(x => x.Key).Take(top).ToList();
}
