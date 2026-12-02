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

    // ---- loading typefaces --------------------------------------------------------------
    //
    // WPF opens a font file by reading every font in its folder (a DirectWrite collection for the folder), and keeps
    // that folder's list for the rest of the process. The first font from a folder can therefore take from 10 ms to
    // several seconds; later fonts from the same folder take about a millisecond. Fonts from folders already read are
    // opened straight away; the first one from any other folder is opened on a background thread, so scrolling never
    // waits for a disk to be read, and the preview draws itself when the font arrives. Fonts WPF cannot open (Adobe's
    // extension-less files and Type 1) are drawn through GDI on the same thread, for the same reason.

    // Loaded typefaces are kept for reuse while scrolling; failures are remembered so a bad file is tried once.
    private static readonly object Gate = new();
    private static readonly Dictionary<string, GlyphTypeface?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> CacheOrder = new();
    private const int CacheLimit = 400;
    private static readonly HashSet<string> ReadFolders = new(StringComparer.OrdinalIgnoreCase);
    // Requests for the background thread: the newest first, so the rows on screen now come before rows scrolled past.
    private static readonly List<(string Key, Action Work)> Queue = new();
    private static readonly Dictionary<string, List<WeakReference<FontPreview>>> Waiting = new(StringComparer.Ordinal);
    private static Thread? _loader;

    private static string KeyFor(string path, int faceIndex) => path + "#" + faceIndex;

    private static bool WpfCanOpen(string path)
    {
        string ext = System.IO.Path.GetExtension(path);
        return ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otf", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".otc", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Opens a font file for drawing, or returns null when WPF cannot use it. Touches what drawing will use, so a damaged
    /// font fails here rather than while drawing. (Counting the character map would read the whole of it: 20 ms a font.)
    /// </summary>
    internal static GlyphTypeface? Open(string path, int faceIndex)
    {
        if (string.IsNullOrEmpty(path) || !WpfCanOpen(path)) return null;
        try
        {
            var builder = new UriBuilder(new Uri(path)) { Fragment = faceIndex > 0 ? faceIndex.ToString() : "" };
            var typeface = new GlyphTypeface(builder.Uri);
            typeface.CharacterToGlyphMap.TryGetValue('a', out ushort glyph);
            _ = typeface.AdvanceWidths[glyph];
            _ = typeface.Height + typeface.Baseline;
            return typeface;
        }
        catch (Exception)
        {
            // WPF reports unreadable fonts with many different exception types; any of them means "no WPF preview".
            return null;
        }
    }

    /// <summary>
    /// True with the typeface (or null for a file that cannot be drawn) when it is ready; false when it is being opened on
    /// the background thread, in which case <paramref name="waiter"/> is told when it is ready.
    /// </summary>
    private static bool TryLoad(string path, int faceIndex, FontPreview waiter, out GlyphTypeface? face)
    {
        face = null;
        if (string.IsNullOrEmpty(path) || !WpfCanOpen(path)) return true;
        string key = KeyFor(path, faceIndex);
        string folder = System.IO.Path.GetDirectoryName(path) ?? "";
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out face)) return true;
            if (!ReadFolders.Contains(folder))
            {
                Enqueue(key, () => Remember(key, folder, Open(path, faceIndex)), waiter);
                return false;
            }
        }
        face = Open(path, faceIndex);
        Remember(key, folder, face);
        return true;
    }

    /// <summary>Has the background thread do <paramref name="work"/>, then tells <paramref name="waiter"/>. Called holding the gate.</summary>
    private static void Enqueue(string key, Action work, FontPreview waiter)
    {
        if (!Waiting.TryGetValue(key, out var waiters))
        {
            Waiting[key] = waiters = new List<WeakReference<FontPreview>>();
            Queue.Add((key, work));
        }
        else
        {
            // Asked for again: move it to the front of the queue.
            int at = Queue.FindIndex(q => q.Key == key);
            if (at >= 0) { var item = Queue[at]; Queue.RemoveAt(at); Queue.Add(item); }
        }
        if (!waiters.Any(w => w.TryGetTarget(out var p) && ReferenceEquals(p, waiter))) waiters.Add(new WeakReference<FontPreview>(waiter));
        waiter._wantedKey = key;
        StartLoader();
        Monitor.PulseAll(Gate);
    }

    private static void Remember(string key, string folder, GlyphTypeface? face)
    {
        lock (Gate)
        {
            if (face is not null) ReadFolders.Add(folder); // a file that failed early may not have read its folder
            if (Cache.ContainsKey(key)) return;
            Cache[key] = face;
            CacheOrder.AddLast(key);
            while (CacheOrder.Count > CacheLimit) { Cache.Remove(CacheOrder.First!.Value); CacheOrder.RemoveFirst(); }
        }
    }

    private static void StartLoader()
    {
        if (_loader is not null) return;
        _loader = new Thread(LoadInBackground) { IsBackground = true, Name = "font-preview-loader" };
        _loader.Start();
    }

    private static void LoadInBackground()
    {
        while (true)
        {
            (string Key, Action Work) next;
            lock (Gate)
            {
                while (Queue.Count == 0) Monitor.Wait(Gate);
                next = Queue[^1];
                Queue.RemoveAt(Queue.Count - 1);
                // A row scrolled out of view, or showing another font now, no longer needs it.
                if (!Waiting.TryGetValue(next.Key, out var waiters)
                    || !waiters.Any(w => w.TryGetTarget(out var p) && p._wantedKey == next.Key))
                {
                    Waiting.Remove(next.Key);
                    continue;
                }
            }
            // Nothing may end this thread: every preview from a folder not yet read waits on it.
            try { next.Work(); }
            catch (Exception) { }
            List<WeakReference<FontPreview>>? ready;
            lock (Gate) { Waiting.Remove(next.Key, out ready); }
            foreach (var weak in ready ?? new())
                if (weak.TryGetTarget(out var preview))
                    try { preview.Dispatcher.BeginInvoke(() => preview.OnTypefaceReady(next.Key)); }
                    catch (Exception) { } // that window's thread has ended
        }
    }

    // The font this preview is waiting for, read by the background thread to skip fonts no longer wanted.
    private volatile string? _wantedKey;

    private void OnTypefaceReady(string key)
    {
        if (_wantedKey != key) return;
        _layout = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    // ---- layout -------------------------------------------------------------------------

    private sealed record Line(ushort[] Glyphs, double[] Advances, double Width);

    private sealed record LayoutResult(GlyphTypeface? Face, bool Pending, List<Line> Lines, double LineHeight, double Baseline, double MaxWidth);

    // Measuring and drawing need the same layout; it is kept until a property or (when wrapping) the width changes.
    private LayoutResult? _layout;

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FilePathProperty || e.Property == FaceIndexProperty || e.Property == TextProperty
            || e.Property == SizeProperty || e.Property == WrapProperty) _layout = null;
    }

    private LayoutResult Layout(double maxWidth)
    {
        if (_layout is { } cached && (!Wrap || cached.MaxWidth == maxWidth)) return cached;
        _wantedKey = null;
        if (!TryLoad(FilePath, FaceIndex, this, out var face)) return _layout = new LayoutResult(null, true, new List<Line>(), 0, 0, maxWidth);
        var lines = new List<Line>();
        if (face is null || string.IsNullOrEmpty(Text)) return _layout = new LayoutResult(face, false, lines, 0, 0, maxWidth);
        try { LayLines(face, lines, maxWidth); }
        catch (Exception)
        {
            // A font damaged somewhere the first look did not reach: shown as not available rather than stopping WBFonts.
            lines.Clear();
            return _layout = new LayoutResult(null, false, lines, 0, 0, maxWidth);
        }
        return _layout = new LayoutResult(face, false, lines, face.Height * Size, face.Baseline * Size, maxWidth);
    }

    private void LayLines(GlyphTypeface face, List<Line> lines, double maxWidth)
    {
        string text = Text;
        double size = Size;
        bool wrap = Wrap;
        var glyphs = new List<ushort>();
        var advances = new List<double>();
        double width = 0;
        void Flush() { lines.Add(new Line(glyphs.ToArray(), advances.ToArray(), width)); glyphs.Clear(); advances.Clear(); width = 0; }
        var map = face.CharacterToGlyphMap;
        var widths = face.AdvanceWidths;
        bool any = false;
        int lastSpace = -1;
        for (int i = 0; i < text.Length; i++)
        {
            int cp = char.ConvertToUtf32(text, i);
            if (char.IsHighSurrogate(text[i])) i++;
            if (cp == '\n') { Flush(); continue; }
            if (!map.TryGetValue(cp, out ushort glyph)) { if (!map.TryGetValue(' ', out glyph)) continue; }
            else if (cp != ' ') any = true;
            double advance = widths[glyph] * size;
            if (wrap && width + advance > maxWidth && glyphs.Count > 0)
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
    }

    // The last GDI picture and the font it shows: kept on screen while the same font is drawn again with new text or at a
    // new size, so typing in the preview box or dragging the size slider never blanks the row.
    private (string Font, System.Windows.Media.Imaging.BitmapSource Image)? _lastGdi;

    /// <summary>The GDI picture when it has been drawn; otherwise asks the background thread for it (Pending).</summary>
    private (System.Windows.Media.Imaging.BitmapSource? Image, bool Pending) GdiImage()
    {
        if (string.IsNullOrEmpty(GdiSource) || string.IsNullOrEmpty(Text)) return (null, false);
        var ink = Foreground is SolidColorBrush solid ? solid.Color : Colors.Black;
        string source = GdiSource, family = GdiFamily, text = Text;
        int weight = GdiWeight;
        bool italic = GdiItalic;
        double size = Size, dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        string font = $"{source}|{family}|{weight}|{italic}";
        string key = GdiPreview.KeyFor(source, family, weight, italic, text, size, dpi, ink);
        if (GdiPreview.TryGetCached(key, out var image))
        {
            _lastGdi = image is null ? null : (font, image);
            return (image, false);
        }
        lock (Gate) Enqueue("gdi|" + key, () => GdiPreview.Render(source, family, weight, italic, text, size, dpi, ink), this);
        return _lastGdi is { } last && last.Font == font ? (last.Image, false) : (null, true);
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
        var layout = Layout(max);
        // While the font is being opened, a line's room is kept, so the row hardly moves when it arrives.
        if (layout.Pending) return new Size(0, Math.Ceiling(Size * 1.3));
        if (layout.Lines.Count == 0)
        {
            var (image, drawing) = GdiImage();
            if (image is not null) return new Size(Math.Min(image.Width, max), image.Height);
            if (drawing) return new Size(0, Math.Ceiling(Size * 1.3));
            var f = Fallback();
            return new Size(Math.Min(f.Width, max), Math.Max(f.Height, 4));
        }
        return new Size(Math.Min(layout.Lines.Max(l => l.Width), max), layout.LineHeight * layout.Lines.Count);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (face, pending, lines, lineHeight, baseline, _) = Layout(ActualWidth);
        if (pending) return;
        if (face is null || lines.Count == 0)
        {
            var (image, drawing) = GdiImage();
            if (drawing) return;
            if (image is not null)
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
                dc.DrawImage(image, new Rect(0, 0, image.Width, image.Height));
                dc.Pop();
                return;
            }
            var fallback = Fallback();
            dc.DrawText(fallback, new Point(0, Math.Max(0, (ActualHeight - fallback.Height) / 2)));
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
