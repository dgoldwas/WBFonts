using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WBFonts.Core.Data;
using WBFonts.Core.Fonts;
using WBFonts.Core.Library;

namespace WBFonts.App;

/// <summary>
/// Builds and queries the "looks like" index. Each face's telling letters are drawn once, reduced by
/// <see cref="ShapeMatcher"/> and stored in the catalogue, so later searches are instant. New fonts are studied in the
/// background soon after they arrive. Drawing uses the
/// same two routes as the previews: WPF for ordinary font files, GDI for Type 1 and Adobe's files.
/// </summary>
internal sealed class SimilarityIndex(Database db)
{
    private const double DrawSize = 72;

    public int Pending => db.GetFaceIdsWithoutShape().Count;

    private readonly object _gate = new();
    private Task<int>? _running;
    private Thread? _thread;
    private IProgress<ImportProgress>? _progress;

    /// <summary>
    /// Studies, quietly and at low priority, every face not examined yet: called after fonts are added and at start-up,
    /// so Find similar rarely has to wait. Does nothing while a pass is running; that pass picks up new faces too.
    /// </summary>
    public void StudyInBackground(CancellationToken cancel)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false }) return;
            if (db.GetFaceIdsWithoutShape().Count == 0) return;
            _running = Start(null, ThreadPriority.BelowNormal, cancel);
            _running.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // a closed database ends it; nothing to report
        }
    }

    /// <summary>
    /// Indexes every face that has not been examined yet, reporting progress; joins a background pass if one is running
    /// (it then runs at normal priority). Returns how many were examined.
    /// </summary>
    public Task<int> EnsureAsync(IProgress<ImportProgress>? progress, CancellationToken cancel = default)
    {
        lock (_gate)
        {
            _progress = progress;
            if (_running is { IsCompleted: false } running)
            {
                try { if (_thread is { } thread) thread.Priority = ThreadPriority.Normal; } catch (ThreadStateException) { }
                return running;
            }
            _running = Start(progress, ThreadPriority.Normal, cancel);
            return _running;
        }
    }

    private Task<int> Start(IProgress<ImportProgress>? progress, ThreadPriority priority, CancellationToken cancel)
    {
        _progress = progress;
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        // WPF drawing needs a single-threaded apartment; keep it off the window's own thread.
        var thread = new Thread(() =>
        {
            try { done.SetResult(Index(cancel)); }
            catch (OperationCanceledException) { done.SetCanceled(cancel); }
            catch (Exception ex) { done.SetException(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "similarity-index", Priority = priority };
        thread.SetApartmentState(ApartmentState.STA);
        _thread = thread;
        thread.Start();
        return done.Task;
    }

    private int Index(CancellationToken cancel)
    {
        int total = 0;
        // Fonts added while a pass runs are picked up by going round again until nothing is left.
        for (var todo = db.GetFaceIdsWithoutShape(); todo.Count > 0; todo = db.GetFaceIdsWithoutShape())
        {
            int done = 0;
            foreach (var chunk in todo.Chunk(100))
            {
                cancel.ThrowIfCancellationRequested();
                var batch = new List<(long, byte[])>();
                foreach (var face in db.GetFacesByIds(chunk))
                {
                    cancel.ThrowIfCancellationRequested();
                    _progress?.Report(new ImportProgress(done++, todo.Count, face.DisplayName));
                    byte[]? features = null;
                    try { features = Compute(face); }
                    catch (Exception) { /* a font that cannot be drawn simply has no shape to compare */ }
                    batch.Add((face.Id, features ?? Array.Empty<byte>()));
                }
                db.SaveShapes(batch);
                if (done % 1000 < 100) GC.Collect(); // render targets hold unmanaged memory; give it back as we go
            }
            total += todo.Count;
            _progress?.Report(new ImportProgress(todo.Count, todo.Count, ""));
        }
        return total;
    }

    /// <summary>The faces most like the given one, closest first; null when that face has no usable letters.</summary>
    public IReadOnlyList<(long FaceId, double Distance)>? Similar(long faceId, int top)
    {
        var shapes = db.GetShapes();
        if (!shapes.TryGetValue(faceId, out var target) || target.Length != ShapeMatcher.Length) return null;
        return ShapeMatcher.Rank(target, shapes, top, exclude: faceId);
    }

    private static byte[]? Compute(FaceRow face)
    {
        if (face.Missing || face.IsSymbol) return null;
        var item = new FaceItem(face, "");
        GlyphTypeface? typeface = LoadTypeface(face.FilePath, face.FaceIndex);
        var features = new byte[ShapeMatcher.Length];
        double capitalHeight = 0;
        int drawn = 0;
        for (int i = 0; i < ShapeMatcher.Characters.Length; i++)
        {
            char ch = ShapeMatcher.Characters[i];
            var (coverage, width, height) = typeface is not null ? DrawWpf(typeface, ch) : DrawGdi(item, ch);
            if (coverage is null) continue;
            if (i == 0) capitalHeight = ShapeMatcher.InkHeight(coverage, width, height); // 'H' sets the scale for the rest
            if (ShapeMatcher.Encode(coverage, width, height, capitalHeight, features.AsSpan(i * ShapeMatcher.PerCharacter))) drawn++;
        }
        return drawn >= ShapeMatcher.Characters.Length / 2 ? features : null;
    }

    private static GlyphTypeface? LoadTypeface(string path, int faceIndex)
    {
        string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".ttf" or ".otf" or ".ttc" or ".otc")) return null;
        try
        {
            var typeface = new GlyphTypeface(new UriBuilder(new Uri(path)) { Fragment = faceIndex > 0 ? faceIndex.ToString() : "" }.Uri);
            _ = typeface.CharacterToGlyphMap.Count;
            return typeface;
        }
        catch (Exception) { return null; }
    }

    private static (byte[]? Coverage, int Width, int Height) DrawWpf(GlyphTypeface typeface, char ch)
    {
        if (!typeface.CharacterToGlyphMap.TryGetValue(ch, out ushort glyph)) return (null, 0, 0);
        var outline = typeface.GetGlyphOutline(glyph, DrawSize, DrawSize);
        var bounds = outline.Bounds;
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return (null, 0, 0);
        int width = (int)Math.Ceiling(bounds.Width) + 2, height = (int)Math.Ceiling(bounds.Height) + 2;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(1 - bounds.X, 1 - bounds.Y));
            dc.DrawGeometry(Brushes.Black, null, outline);
        }
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        return (Alpha(target), width, height);
    }

    private static (byte[]? Coverage, int Width, int Height) DrawGdi(FaceItem item, char ch)
    {
        var image = GdiPreview.Render(item.GdiSource, item.GdiFamily, item.GdiWeight, item.GdiItalic, ch.ToString(), DrawSize, 1, Colors.Black);
        return image is null ? (null, 0, 0) : (Alpha(image), image.PixelWidth, image.PixelHeight);
    }

    private static byte[] Alpha(BitmapSource image)
    {
        int width = image.PixelWidth, height = image.PixelHeight;
        var pixels = new byte[width * height * 4];
        image.CopyPixels(pixels, width * 4, 0);
        var alpha = new byte[width * height];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = pixels[i * 4 + 3];
        return alpha;
    }
}
