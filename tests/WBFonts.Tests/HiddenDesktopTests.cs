using System.Windows;
using System.Windows.Interop;

namespace WBFonts.Tests;

/// <summary>No test window may ever appear on the screen of the person at the computer.</summary>
[Collection("ui")]
public sealed class HiddenDesktopTests(Ui ui)
{
    [Fact]
    public void Windows_and_dialogs_open_on_the_hidden_desktop() => ui.Run(() =>
    {
        HiddenDesktop.Require();
        Assert.StartsWith("WBFonts.Tests-", HiddenDesktop.Current());
        var window = new Window { Width = 300, Height = 200, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        var dialog = new Window { Width = 200, Height = 100, Owner = window, ShowInTaskbar = false, Content = "Test" };
        string at = "";
        dialog.ContentRendered += (_, _) => { at = HiddenDesktop.Of(new WindowInteropHelper(dialog).Handle); dialog.Close(); };
        dialog.ShowDialog();
        Assert.Equal(HiddenDesktop.Name, at);
        Assert.Equal(HiddenDesktop.Name, HiddenDesktop.Of(new WindowInteropHelper(window).Handle));
        window.Close();
    });

    /// <summary>Opens nothing: the thread of this test is an ordinary one, on whatever desktop the tests were started from.</summary>
    [Fact]
    public void Anywhere_else_it_refuses()
    {
        string? said = null;
        var ordinary = new Thread(() => { try { HiddenDesktop.Require(); } catch (InvalidOperationException ex) { said = ex.Message; } });
        ordinary.Start();
        ordinary.Join();
        Assert.StartsWith("No window was opened", said);
    }
}
