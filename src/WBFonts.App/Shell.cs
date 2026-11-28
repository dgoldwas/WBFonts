using System.Windows;
using Microsoft.Win32;

namespace WBFonts.App;

/// <summary>Windows shell integration: the tray icon, starting at sign-in and showing files in Explorer.</summary>
public static class Shell
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WBFonts";

    /// <summary>The application icon at the size the notification area wants.</summary>
    public static System.Drawing.Icon LoadIcon(int size)
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/assets/WBFonts.ico"));
        using var stream = resource!.Stream;
        return new System.Drawing.Icon(stream, size, size);
    }

    public static bool StartsAtSignIn
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue(RunValue) is string; }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --background");
            else key.DeleteValue(RunValue, false);
        }
    }

    public static void RevealInExplorer(string path)
    {
        if (!System.IO.File.Exists(path)) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }
}

/// <summary>The notification-area icon that keeps WBFonts reachable while its window is closed.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly System.Drawing.Icon _image = Shell.LoadIcon(System.Windows.Forms.SystemInformation.SmallIconSize.Width);

    public TrayIcon(Action open, Action deactivateAll, Action exit)
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open WBFonts", null, (_, _) => open());
        menu.Items.Add("Deactivate all fonts", null, (_, _) => deactivateAll());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());
        _icon = new System.Windows.Forms.NotifyIcon { Icon = _image, Text = "WBFonts", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) open(); };
    }

    public void SetStatus(string text) => _icon.Text = text.Length > 60 ? text[..60] : text;

    /// <summary>Shows a Windows notification from the WBFonts icon.</summary>
    public void Notify(string title, string text) =>
        _icon.ShowBalloonTip(5000, title, text.Length > 250 ? text[..247] + "…" : text, System.Windows.Forms.ToolTipIcon.None);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _image.Dispose();
    }
}
