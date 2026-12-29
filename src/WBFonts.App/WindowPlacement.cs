using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WBFonts.Core;

namespace WBFonts.App;

/// <summary>A rectangle in screen pixels, which can be left of or above the main monitor (negative).</summary>
public readonly record struct PixelRect(double Left, double Top, double Width, double Height)
{
    [JsonIgnore] public double Right => Left + Width;
    [JsonIgnore] public double Bottom => Top + Height;

    public double Overlap(PixelRect other) =>
        Math.Max(0, Math.Min(Right, other.Right) - Math.Max(Left, other.Left)) * Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top));
}

/// <param name="Work">The part of <paramref name="Bounds"/> the taskbar leaves.</param>
/// <param name="Scale">Its display scale: 1.5 for 150%.</param>
public sealed record MonitorArea(string Name, PixelRect Bounds, PixelRect Work, double Scale, bool Primary);

/// <param name="Normal">Where the window is when it isn't maximized; kept while it is, to go back to.</param>
/// <param name="Monitor">The monitor it was on, with that monitor's place and display scale then.</param>
public sealed record SavedPlacement(PixelRect Normal, bool Maximized, string Monitor, PixelRect MonitorBounds, double Scale);

/// <summary>
/// Remembers where each window was, its size and whether it was maximized, and opens it there again. Kept in windows.json in
/// this PC's data folder rather than in the library database, because it belongs to the PC's screens and not to a library.
/// </summary>
public static class WindowPlacement
{
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(Engine.DefaultDataFolder, "windows.json");

    /// <summary>
    /// Puts <paramref name="window"/> back where it was when it opens, and saves where it is shortly after each move or resize and
    /// when it closes. Call it before the window is shown. With nothing usable saved, the window opens at its own size where
    /// its WindowStartupLocation says.
    /// </summary>
    public static void Track(Window window, string name)
    {
        IntPtr handle = IntPtr.Zero;
        PixelRect normal = default;
        MonitorArea? monitor = null;
        bool maximized = false, ready = false;
        bool unread = false; // another program held windows.json: the place saved there is still the good one, until the window is moved
        (PixelRect Normal, bool Maximized)? shown = null; // how such a window opened, once it is on screen
        var timer = new DispatcherTimer(DispatcherPriority.Background, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(500) };

        void Capture()
        {
            if (!ready || handle == IntPtr.Zero || IsIconic(handle)) return; // minimized: keep what it goes back to
            var monitors = Monitors();
            if (MonitorOf(handle, monitors) is not { } current) return;
            maximized = IsZoomed(handle);
            if (!maximized) normal = RectOf(handle);
            else if (monitor is not null && monitor.Bounds != current.Bounds)
                // Moved to another monitor while maximized: restoring belongs there too.
                normal = Fit(Carry(normal, monitor.Bounds, monitor.Scale, current), current, [current], MinimumOf(window, current), Overhang(current));
            monitor = current;
        }

        bool Untouched() => shown is not { } first || maximized == first.Maximized && normal == first.Normal; // as it opened, not where the user put it

        void Opened()
        {
            if (!unread) return;
            Capture();
            shown = (normal, maximized);
        }

        void SaveNow()
        {
            timer.Stop();
            if (unread && Untouched()) return;
            unread = false;
            if (monitor is not null && normal.Width > 0 && normal.Height > 0)
                Save(name, new SavedPlacement(normal, maximized, monitor.Name, monitor.Bounds, monitor.Scale));
        }

        void Moved()
        {
            if (!ready) return;
            Capture();
            timer.Stop();
            timer.Start();
        }

        timer.Tick += (_, _) => { Capture(); SaveNow(); };
        window.SourceInitialized += (_, _) =>
        {
            handle = new WindowInteropHelper(window).Handle;
            var monitors = Monitors();
            if (monitors.Count > 0)
            {
                var saved = Load(name, out unread);
                PixelRect place;
                if (saved is not null)
                {
                    place = Resolve(saved, monitors, m => MinimumOf(window, m));
                    // Another window of this kind is already there: open a step down and to the right, so both can be seen.
                    var others = Application.Current?.Windows.OfType<Window>().Where(w => w != window && w.GetType() == window.GetType() && w.IsVisible)
                        .Select(w => RectOf(new WindowInteropHelper(w).Handle)).ToList() ?? [];
                    for (int i = 0; i < 10 && others.Any(o => Math.Abs(o.Left - place.Left) < 4 && Math.Abs(o.Top - place.Top) < 4); i++)
                    {
                        var on = Best(place, monitors);
                        place = Fit(place with { Left = place.Left + 28 * on.Scale, Top = place.Top + 28 * on.Scale }, on, monitors, MinimumOf(window, on), Overhang(on));
                    }
                }
                else
                {
                    var now = RectOf(handle);
                    var on = MonitorOf(handle, monitors) ?? Best(now, monitors);
                    place = Fit(now, on, monitors, MinimumOf(window, on), Overhang(on));
                }
                if (saved is not null || place != RectOf(handle))
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    Place(handle, place);
                }
                normal = place;
                monitor = Best(place, monitors);
                // Windows maximizes it on the monitor it was just put on, and restores it to that place.
                if (saved?.Maximized == true) { maximized = true; window.WindowState = WindowState.Maximized; }
            }
            ready = true;
        };
        window.Loaded += (_, _) => Opened();
        window.LocationChanged += (_, _) => Moved();
        window.SizeChanged += (_, _) => Moved();
        window.StateChanged += (_, _) => Moved();
        window.Closing += (_, _) => { Capture(); SaveNow(); };
        window.IsVisibleChanged += (_, _) => { if (!window.IsVisible) SaveNow(); };
        window.Closed += (_, _) => { ready = false; SaveNow(); };
    }

    // ---- where to open ---------------------------------------------------------

    /// <summary>Where a window saved as <paramref name="saved"/> opens, unmaximized, on the monitors there are now.</summary>
    /// <param name="minimum">The window's smallest size in pixels on a monitor.</param>
    public static PixelRect Resolve(SavedPlacement saved, IReadOnlyList<MonitorArea> monitors, Func<MonitorArea, Size> minimum)
    {
        // The same monitor in the same place; else another one in exactly that place (Windows renumbers them); else the same one, moved.
        var same = monitors.FirstOrDefault(m => m.Bounds == saved.MonitorBounds && m.Name == saved.Monitor)
            ?? monitors.FirstOrDefault(m => m.Bounds == saved.MonitorBounds)
            ?? monitors.FirstOrDefault(m => m.Name == saved.Monitor);
        var target = same ?? Best(saved.Normal, monitors);
        // With its monitor gone it keeps its place if that is still on a screen, or the matching place on the main monitor.
        var place = same is null && target.Bounds.Overlap(saved.Normal) > 0
            ? saved.Normal with { Width = saved.Normal.Width * target.Scale / saved.Scale, Height = saved.Normal.Height * target.Scale / saved.Scale }
            : Carry(saved.Normal, saved.MonitorBounds, saved.Scale, target);
        return Fit(place, target, monitors, minimum(target), Overhang(target));
    }

    /// <summary>The same place relative to another monitor's corner, at that monitor's display scale.</summary>
    private static PixelRect Carry(PixelRect r, PixelRect from, double fromScale, MonitorArea to)
    {
        double ratio = to.Scale / fromScale;
        return new(to.Bounds.Left + (r.Left - from.Left) * ratio, to.Bounds.Top + (r.Top - from.Top) * ratio, r.Width * ratio, r.Height * ratio);
    }

    /// <summary>
    /// <paramref name="r"/> as it is when all of it is on screen, across monitors too; otherwise moved, and shrunk if it must be,
    /// into the work area of <paramref name="target"/>. <paramref name="overhang"/> is the invisible frame around a window,
    /// which hangs off the screen when the window touches its edge.
    /// </summary>
    public static PixelRect Fit(PixelRect r, MonitorArea target, IReadOnlyList<MonitorArea> monitors, Size minimum, double overhang)
    {
        double width = Math.Max(r.Width, minimum.Width), height = Math.Max(r.Height, minimum.Height);
        r = r with { Width = width, Height = height };
        var seen = new PixelRect(r.Left + overhang, r.Top, Math.Max(1, width - 2 * overhang), Math.Max(1, height - overhang));
        if (monitors.Sum(m => m.Work.Overlap(seen)) >= seen.Width * seen.Height - 1) return r;

        double left = target.Work.Left - overhang, right = target.Work.Right + overhang, top = target.Work.Top, bottom = target.Work.Bottom + overhang;
        width = Math.Min(width, right - left);
        height = Math.Min(height, bottom - top);
        // The top left corner wins if the window's smallest size is bigger than the screen, so the title bar stays in reach.
        return new(Math.Max(left, Math.Min(r.Left, right - width)), Math.Max(top, Math.Min(r.Top, bottom - height)), width, height);
    }

    private static MonitorArea Best(PixelRect r, IReadOnlyList<MonitorArea> monitors)
    {
        var most = monitors.MaxBy(m => m.Bounds.Overlap(r))!;
        return most.Bounds.Overlap(r) > 0 ? most : monitors.FirstOrDefault(m => m.Primary) ?? monitors[0];
    }

    private static Size MinimumOf(Window window, MonitorArea m) => new(window.MinWidth * m.Scale, window.MinHeight * m.Scale);

    private static double Overhang(MonitorArea m) => Math.Ceiling(8 * m.Scale);

    // ---- windows.json ----------------------------------------------------------

    /// <summary>What was saved for a window, or null if there is nothing or it makes no sense.</summary>
    public static SavedPlacement? Load(string name) => Load(name, out _);

    /// <param name="unread">Whether that is because another program kept the file held, so something may well be saved.</param>
    private static SavedPlacement? Load(string name, out bool unread)
    {
        unread = false;
        lock (Gate)
        {
            try
            {
                if (Retry(ReadFile)[name]?.Deserialize<SavedPlacement>() is not { Monitor: not null } p) return null;
                return Sane(p.Normal) && Sane(p.MonitorBounds) && p.Scale is >= 0.5 and <= 10 ? p : null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or FormatException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unread = true; return null; }
        }

        static bool Sane(PixelRect r) => r.Width is >= 50 and <= 100_000 && r.Height is >= 50 and <= 100_000 && Math.Abs(r.Left) <= 1_000_000 && Math.Abs(r.Top) <= 1_000_000;
    }

    public static void Save(string name, SavedPlacement placement)
    {
        lock (Gate)
        {
            try
            {
                Retry(() =>
                {
                    var all = ReadFile();
                    var next = JsonSerializer.SerializeToNode(placement);
                    if (JsonNode.DeepEquals(all[name], next)) return false;
                    all[name] = next;
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    // Written beside the file and swapped in, so a crash can't leave half of it.
                    string temp = FilePath + ".tmp";
                    File.WriteAllText(temp, all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(temp, FilePath, overwrite: true);
                    return true;
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the window just opens where it did before
        }
    }

    // Retry the entire operation, including the read, so another window's changes survive.
    static T Retry<T>(Func<T> action)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (Exception ex) when (attempt < 9 && ex is IOException or UnauthorizedAccessException)
            {
                System.Threading.Thread.Sleep(20);
            }
        }
    }

    private static JsonObject ReadFile()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject all) return new();
            _ = all.Count; // finds a name that is there twice now rather than later
            return all;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FileNotFoundException or DirectoryNotFoundException) { return new(); }
    }

    // ---- Windows ---------------------------------------------------------------

    private static void Place(IntPtr handle, PixelRect r)
    {
        const uint NoSize = 0x1, NoZOrder = 0x4, NoActivate = 0x10;
        int x = (int)Math.Round(r.Left), y = (int)Math.Round(r.Top), w = (int)Math.Round(r.Width), h = (int)Math.Round(r.Height);
        // Moved first and sized after: arriving on a monitor with another display scale makes Windows resize the window.
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, NoSize | NoZOrder | NoActivate);
        SetWindowPos(handle, IntPtr.Zero, x, y, w, h, NoZOrder | NoActivate);
    }

    private static PixelRect RectOf(IntPtr handle) => GetWindowRect(handle, out var r) ? r.ToPixels() : default;

    private static MonitorArea? MonitorOf(IntPtr handle, IReadOnlyList<MonitorArea> monitors) =>
        Describe(MonitorFromWindow(handle, 2)) is { } m ? monitors.FirstOrDefault(x => x.Name == m.Name) ?? m : null; // 2: the nearest

    public static IReadOnlyList<MonitorArea> Monitors()
    {
        var found = new List<MonitorArea>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, IntPtr _, IntPtr _) =>
        {
            if (Describe(monitor) is { } m) found.Add(m);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static MonitorArea? Describe(IntPtr monitor)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
        double scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
        return new(info.Device, info.Monitor.ToPixels(), info.Work.ToPixels(), scale, (info.Flags & 1) != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly PixelRect ToPixels() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
}
