using System.Windows;
using System.Windows.Media;

namespace WBFonts.App;

/// <summary>
/// Draws sample text in a font straight from its file, without activating it. The font is loaded
/// privately by WPF for drawing only, so previewing never changes what other applications can use.
/// </summary>
public sealed class FontPreview : FrameworkElement
{
    public static readonly DependencyProperty FilePathProperty = Register(nameof(FilePath), "");
    public static readonly DependencyProperty FaceIndexProperty = Register(nameof(FaceIndex), 0);
    public static readonly DependencyProperty TextProperty = Register(nameof(Text), "");
    public static readonly DependencyProperty FallbackTextProperty = Register(nameof(FallbackText), "");
    public static readonly DependencyProperty SizeProperty = Register(nameof(Size), 24.0);
    public static readonly DependencyProperty ForegroundProperty = Register<Brush>(nameof(Foreground), Brushes.Black);
    public static readonly DependencyProperty WrapProperty = Register(nameof(Wrap), false);
    public static readonly DependencyProperty GdiSourceProperty = Register(nameof(GdiSource), "");
    public static readonly DependencyProperty GdiFamilyProperty = Register(nameof(GdiFamily), "");
    public static readonly DependencyProperty GdiWeightProperty = Register(nameof(GdiWeight), 400);
    public static readonly DependencyProperty GdiItalicProperty = Register(nameof(GdiItalic), false);

    private static DependencyProperty Register<T>(string name, T defaultValue) => DependencyProperty.Register(name, typeof(T),
        typeof(FontPreview), new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public string FilePath { get => (string)GetValue(FilePathProperty); set => SetValue(FilePathProperty, value); }
    public int FaceIndex { get => (int)GetValue(FaceIndexProperty); set => SetValue(FaceIndexProperty, value); }
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>Shown in the interface font when the file cannot be drawn (for example Type 1 fonts).</summary>
    public string FallbackText { get => (string)GetValue(FallbackTextProperty); set => SetValue(FallbackTextProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public bool Wrap { get => (bool)GetValue(WrapProperty); set => SetValue(WrapProperty, value); }
    /// <summary>What GDI should load when WPF cannot open the file: the path, or "pfm|pfb" for Type 1.</summary>
    public string GdiSource { get => (string)GetValue(GdiSourceProperty); set => SetValue(GdiSourceProperty, value); }
    public string GdiFamily { get => (string)GetValue(GdiFamilyProperty); set => SetValue(GdiFamilyProperty, value); }
    public int GdiWeight { get => (int)GetValue(GdiWeightProperty); set => SetValue(GdiWeightProperty, value); }
    public bool GdiItalic { get => (bool)GetValue(GdiItalicProperty); set => SetValue(GdiItalicProperty, value); }

    // Loaded typefaces are kept for reuse while scrolling; failures are remembered so a bad file is tried once.
    private static readonly Dictionary<string, GlyphTypeface?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> CacheOrder = new();
    private const int CacheLimit = 400;

    internal static GlyphTypeface? Load(string path, int faceIndex)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string key = path + "#" + faceIndex;
        if (Cache.TryGetValue(key, out var cached)) return cached;
        GlyphTypeface? typeface = null;
        string ext = System.IO.Path.GetExtension(path);
        bool wpfCanOpen = ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otf", StringComparison.OrdinalIgnoreCase)
                          || ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otc", StringComparison.OrdinalIgnoreCase);
        if (wpfCanOpen)
        {
            try
            {
                var builder = new UriBuilder(new Uri(path)) { Fragment = faceIndex > 0 ? faceIndex.ToString() : "" };
                typeface = new GlyphTypeface(builder.Uri);
                _ = typeface.CharacterToGlyphMap.Count; // touch the tables now so a damaged font fails here, not while drawing
            }
            catch (Exception)
            {
                // WPF reports unreadable fonts with many different exception types; any of them means "no WPF preview".
                typeface = null;
            }
        }
        Cache[key] = typeface;
        CacheOrder.AddLast(key);
        while (CacheOrder.Count > CacheLimit) { Cache.Remove(CacheOrder.First!.Value); CacheOrder.RemoveFirst(); }
        return typeface;
    }

    private sealed record Line(ushort[] Glyphs, double[] Advances, double Width);

    private (GlyphTypeface? Face, List<Line> Lines, double LineHeight, double Baseline) Layout(double maxWidth)
    {
        var face = Load(FilePath, FaceIndex);
        var lines = new List<Line>();
        if (face is null || string.IsNullOrEmpty(Text)) return (face, lines, 0, 0);
        double size = Size;
        var glyphs = new List<ushort>();
        var advances = new List<double>();
        double width = 0;
        void Flush() { lines.Add(new Line(glyphs.ToArray(), advances.ToArray(), width)); glyphs.Clear(); advances.Clear(); width = 0; }
        var map = face.CharacterToGlyphMap;
        bool any = false;
        int lastSpace = -1;
        for (int i = 0; i < Text.Length; i++)
        {
            int cp = char.ConvertToUtf32(Text, i);
            if (char.IsHighSurrogate(Text[i])) i++;
            if (cp == '\n') { Flush(); continue; }
            if (!map.TryGetValue(cp, out ushort glyph)) { if (!map.TryGetValue(' ', out glyph)) continue; }
            else if (cp != ' ') any = true;
            double advance = face.AdvanceWidths[glyph] * size;
            if (Wrap && width + advance > maxWidth && glyphs.Count > 0)
            {
                // Break after the last space on the line when there is one, so words stay whole.
                int cut = lastSpace >= 0 ? lastSpace + 1 : glyphs.Count;
                var restGlyphs = glyphs.GetRange(cut, glyphs.Count - cut);
                var restAdvances = advances.GetRange(cut, advances.Count - cut);
                glyphs.RemoveRange(cut, glyphs.Count - cut);
                advances.RemoveRange(cut, advances.Count - cut);
                width = advances.Sum();
                Flush();
                glyphs.AddRange(restGlyphs);
                advances.AddRange(restAdvances);
                width = advances.Sum();
                lastSpace = -1;
            }
            if (cp == ' ') lastSpace = glyphs.Count;
            glyphs.Add(glyph);
            advances.Add(advance);
            width += advance;
        }
        if (glyphs.Count > 0) Flush();
        if (!any) lines.Clear(); // the font has none of the sample characters (symbol fonts, other scripts)
        return (face, lines, face.Height * size, face.Baseline * size);
    }

    private System.Windows.Media.Imaging.BitmapSource? GdiImage()
    {
        if (string.IsNullOrEmpty(GdiSource) || string.IsNullOrEmpty(Text)) return null;
        var ink = Foreground is SolidColorBrush solid ? solid.Color : Colors.Black;
        return GdiPreview.Render(GdiSource, GdiFamily, GdiWeight, GdiItalic, Text, Size, VisualTreeHelper.GetDpi(this).PixelsPerDip, ink);
    }

    private FormattedText Fallback()
    {
        string text = FallbackText.Length > 0 ? FallbackText : Text;
        return new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), Math.Min(Size, 15), Brushes.Gray, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double max = double.IsInfinity(availableSize.Width) ? 4000 : availableSize.Width;
        var (_, lines, lineHeight, _) = Layout(max);
        if (lines.Count == 0)
        {
            if (GdiImage() is { } image) return new Size(Math.Min(image.Width, max), image.Height);
            var f = Fallback();
            return new Size(Math.Min(f.Width, max), Math.Max(f.Height, 4));
        }
        return new Size(Math.Min(lines.Max(l => l.Width), max), lineHeight * lines.Count);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (face, lines, lineHeight, baseline) = Layout(ActualWidth);
        if (face is null || lines.Count == 0)
        {
            if (GdiImage() is { } image)
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
                dc.DrawImage(image, new Rect(0, 0, image.Width, image.Height));
                dc.Pop();
                return;
            }
            dc.DrawText(Fallback(), new Point(0, Math.Max(0, (ActualHeight - Fallback().Height) / 2)));
            return;
        }
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
        float dpi = (float)VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Glyphs.Length == 0) continue;
            var run = new GlyphRun(face, 0, false, Size, dpi, line.Glyphs, new Point(0, baseline + i * lineHeight),
                line.Advances, null, null, null, null, null, null);
            dc.DrawGlyphRun(Foreground, run);
        }
        dc.Pop();
    }
}
