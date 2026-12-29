using System.Diagnostics;
using System.IO;
using System.Windows;
using WBFonts.Core.Updates;

namespace WBFonts.App;

/// <summary>What the Help menu does, in the main window and in the start window: the Help window (F1), the data folder and About.</summary>
internal static class HelpCommands
{
    private static HelpWindow? _open;

    /// <summary>Opens the Help window, or brings it forward, at the topic holding <paramref name="anchor"/> when one is given.</summary>
    public static HelpWindow Show(Window owner, string? anchor = null)
    {
        if (_open is null)
        {
            var help = _open = new HelpWindow { Owner = owner };
            help.Closed += (_, _) => _open = null;
            help.Show();
        }
        else
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
        }
        if (anchor != null) _open.ShowTopic(anchor);
        return _open;
    }

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    public static void About(Window owner) =>
        Msg.Show(owner, $"WBFonts {UpdateService.CurrentVersion}\nWarm Butter Design\n\nA font manager for Windows: libraries and sets, activation on demand, " +
                        "Google Fonts and the fonts Adobe Creative Cloud has synced.\n\n" +
                        $"Copyright (c) 2026 Warm Butter Design. Free and open source under the MIT License.\n\n{HelpLinks.WarmButter}\n{HelpLinks.Repository}", "About WBFonts");
}
