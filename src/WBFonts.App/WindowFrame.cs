using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace WBFonts.App;

/// <summary>
/// Merges the title bar into the window's own top bar, as FrameGrabber and VideoTrimmer do. WPF's <see cref="WindowChrome"/> keeps the
/// native frame, so resizing, snapping, the shadow and the system menu stay Windows' own. On top of that this:
/// answers hit tests over the maximize button as HTMAXBUTTON so Windows 11 shows snap layouts there; pads the content
/// while maximized, when the window hangs past the screen by its frame; and colors the border to match the theme.
/// </summary>
public static class WindowFrame
{
    const int WM_NCHITTEST = 0x0084;
    const int WM_NCMOUSEMOVE = 0x00A0;
    const int WM_NCLBUTTONDOWN = 0x00A1;
    const int WM_NCLBUTTONUP = 0x00A2;
    const int WM_NCLBUTTONDBLCLK = 0x00A3;
    const int WM_NCMOUSELEAVE = 0x02A2;
    const int WM_NCRBUTTONDOWN = 0x00A4;
    const int HTCAPTION = 2;
    const int HTMAXBUTTON = 9;

    const double ResizeBorder = 6;

    /// <param name="exactCaption">
    /// Whether dragging stops exactly <paramref name="captionHeight"/> below the top of <paramref name="root"/>. Otherwise it goes
    /// on for the resize border's height, because WindowChrome counts the caption from below that border.
    /// </param>
    public static void Attach(Window window, FrameworkElement root, Button? minimize, Button? maximize, Button? close, double captionHeight, bool exactCaption = false)
    {
        var chrome = new WindowChrome
        {
            CaptionHeight = captionHeight,
            ResizeBorderThickness = new Thickness(ResizeBorder),
            GlassFrameThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        };
        WindowChrome.SetWindowChrome(window, chrome);

        if (minimize is not null) minimize.Click += (_, _) => window.WindowState = WindowState.Minimized;
        if (maximize is not null) maximize.Click += (_, _) => ToggleMaximized(window);
        if (close is not null) close.Click += (_, _) => window.Close();

        void Pad()
        {
            bool maximized = window.WindowState == WindowState.Maximized;
            root.Margin = maximized ? MaximizedInset(window) : new Thickness(0);
            if (exactCaption) chrome.CaptionHeight = root.Margin.Top + captionHeight - ResizeBorder;
            if (maximize?.Content is string)
            {
                maximize.Content = maximized ? "\uE923" : "\uE922";
                AutomationProperties.SetName(maximize, maximized ? "Restore down" : "Maximize");
            }
            else if (maximize?.Content is Path glyph)
                glyph.Data = Geometry.Parse(maximized ? "M2.5,0.5 H9.5 V7.5 M0.5,2.5 H7.5 V9.5 H0.5 Z" : "M0.5,0.5 H9.5 V9.5 H0.5 Z");
        }

        window.StateChanged += (_, _) => Pad();
        // A window sized to its content is measured with the standard Windows frame before the chrome above removes it,
        // which leaves an unpainted (black) strip along its right and bottom edges. Measuring again once shown fits it.
        if (window.SizeToContent != SizeToContent.Manual)
            window.ContentRendered += (_, _) =>
            {
                double width = window.ActualWidth, height = window.ActualHeight;
                var fit = window.SizeToContent;
                window.SizeToContent = SizeToContent.Manual;
                window.SizeToContent = fit;
                window.UpdateLayout();
                // Stay centred where it opened.
                if (window.WindowStartupLocation != WindowStartupLocation.Manual)
                {
                    window.Left += (width - window.ActualWidth) / 2;
                    window.Top += (height - window.ActualHeight) / 2;
                }
            };
        window.SourceInitialized += (_, _) =>
        {
            Pad();
            Recolor(window);
            if (maximize is not null) HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(SnapHook(window, maximize));
        };
        Action recolor = () => Recolor(window);
        Theme.Changed += recolor;
        window.Closed += (_, _) => Theme.Changed -= recolor;
    }

    /// <summary>
    /// A tooltip for text in the part of a window that drags it. Windows handles the pointer there, so WPF never sees it
    /// over the text and an ordinary tooltip would not open.
    /// </summary>
    public static void CaptionTip(Window window, FrameworkElement text, Func<string> tip)
    {
        var shown = new ToolTip { PlacementTarget = text, Placement = PlacementMode.Bottom, VerticalOffset = 4 };
        var timer = new DispatcherTimer();
        void Close() { timer.Stop(); shown.IsOpen = false; }
        // Opens it once the pointer has rested there, then keeps looking whether the pointer has left.
        timer.Tick += (_, _) =>
        {
            if (!window.IsActive || !text.IsVisible || GetCursorPos(out var at) && !Over(text, at.X, at.Y)) { Close(); return; }
            if (!shown.IsOpen) { shown.Content = tip(); shown.IsOpen = true; timer.Interval = TimeSpan.FromMilliseconds(100); }
        };
        window.SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(
            (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == WM_NCMOUSEMOVE && wParam == HTCAPTION && Over(text, lParam)) { if (!timer.IsEnabled) { timer.Interval = TimeSpan.FromMilliseconds(400); timer.Start(); } }
                else if (msg is WM_NCMOUSEMOVE or WM_NCLBUTTONDOWN or WM_NCRBUTTONDOWN) Close();
                return IntPtr.Zero;
            });
        window.Closed += (_, _) => Close();
    }

    public static void ToggleMaximized(Window window) =>
        window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    static HwndSourceHook SnapHook(Window window, Button maximize)
    {
        var pressed = false;
        return (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            switch (msg)
            {
                case WM_NCHITTEST when maximize.IsVisible && Over(maximize, lParam):
                    handled = true;
                    return HTMAXBUTTON;
                case WM_NCMOUSEMOVE:
                    if (wParam != HTMAXBUTTON) pressed = false;
                    maximize.Tag = wParam == HTMAXBUTTON ? pressed ? "pressed" : "hover" : null;
                    break;
                case WM_NCMOUSELEAVE:
                    pressed = false;
                    maximize.Tag = null;
                    break;
                case WM_NCLBUTTONDOWN or WM_NCLBUTTONDBLCLK when wParam == HTMAXBUTTON:
                    // Handled here, or Windows would draw and track its own old-style button.
                    pressed = true;
                    maximize.Tag = "pressed";
                    handled = true;
                    break;
                case WM_NCLBUTTONUP when wParam == HTMAXBUTTON:
                    if (pressed) ToggleMaximized(window);
                    pressed = false;
                    maximize.Tag = null;
                    handled = true;
                    break;
            }
            return IntPtr.Zero;
        };
    }

    static bool Over(FrameworkElement element, IntPtr lParam) => Over(element, (short)((long)lParam & 0xFFFF), (short)(((long)lParam >> 16) & 0xFFFF));

    static bool Over(FrameworkElement element, int x, int y)
    {
        try
        {
            var point = element.PointFromScreen(new Point(x, y));
            return point.X >= 0 && point.Y >= 0 && point.X < element.ActualWidth && point.Y < element.ActualHeight;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The frame a maximized window hangs past the screen by, in device-independent pixels.</summary>
    static Thickness MaximizedInset(Window window)
    {
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var frame = (GetSystemMetrics(32) + GetSystemMetrics(92)) / scale; // SM_CXSIZEFRAME + SM_CXPADDEDBORDER
        return new Thickness(frame);
    }

    static void Recolor(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        try
        {
            var dark = Theme.IsDark ? 1 : 0;
            DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            var round = 2;
            DwmSetWindowAttribute(handle, 33, ref round, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE: round
            var border = ColorRef(Theme.WindowBorder);
            DwmSetWindowAttribute(handle, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
            var caption = ColorRef(Theme.Base);
            DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR
        }
        catch (DllNotFoundException)
        {
            // Without DWM there is no frame to color.
        }
    }

    static int ColorRef(Color c) => c.R | c.G << 8 | c.B << 16;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    [StructLayout(LayoutKind.Sequential)]
    struct ScreenPoint { public int X, Y; }

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out ScreenPoint point);
}
