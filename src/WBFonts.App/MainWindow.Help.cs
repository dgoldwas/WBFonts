using System.Windows;

namespace WBFonts.App;

// The Help menu: the Help window (F1), and the links to WBFonts on GitHub.
public partial class MainWindow
{
    private HelpWindow? _help;

    /// <summary>Opens the Help window, or brings it forward, at the topic holding <paramref name="anchor"/> when one is given.</summary>
    private void ShowHelp(string? anchor = null)
    {
        if (_help is null)
        {
            _help = new HelpWindow { Owner = this };
            _help.Closed += (_, _) => _help = null;
            _help.Show();
        }
        else
        {
            if (_help.WindowState == WindowState.Minimized) _help.WindowState = WindowState.Normal;
            _help.Activate();
        }
        if (anchor != null) _help.ShowTopic(anchor);
    }

    private void OnHelpFaq(object sender, RoutedEventArgs e) => ShowHelp(HelpContent.FaqAnchor);
    private void OnHelpShortcuts(object sender, RoutedEventArgs e) => ShowHelp("keyboard-shortcuts");
    private void OnReportProblem(object sender, RoutedEventArgs e) => HelpLinks.ReportProblem();
    private void OnWhatsNew(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.Changelog);
    private void OnOpenGitHub(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.Repository);
    private void OnOpenWarmButter(object sender, RoutedEventArgs e) => HelpLinks.Open(HelpLinks.WarmButter);
}
