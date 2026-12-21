using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace WBFonts.App;

// Samples of Google Fonts families that aren't downloaded. A row asks for its sample when it comes into view; once scrolling
// pauses, the samples for the rows still on screen are fetched (a few kilobytes each) and kept, so rows flown past are never
// fetched and nothing is fetched twice.
public partial class MainWindow
{
    private readonly HashSet<GoogleItem> _googleWanted = new();
    private readonly DispatcherTimer _googlePump = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _googleTextTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private string _googleSampleText = "";

    /// <summary>The sentence the Google samples show. It follows the preview text once typing pauses, so a row never draws new words with an old sample.</summary>
    public string GoogleSampleText
    {
        get => _googleSampleText;
        private set { _googleSampleText = value; Notify(nameof(GoogleSampleText)); }
    }

    private void InitGooglePreviews()
    {
        _googleSampleText = PreviewText;
        GoogleItem.PreviewSource = GooglePreviewPath;
        _googlePump.Tick += (_, _) => FetchWantedPreviews();
        _googleTextTimer.Tick += (_, _) =>
        {
            _googleTextTimer.Stop();
            if (GoogleSampleText == PreviewText) return;
            GoogleSampleText = PreviewText;
            RefreshGooglePreviews();
            if (GoogleList.IsVisible) ShowGoogleDetails();
        };
        // Old samples go in the background; they come back if they're needed again.
        Task.Run(() => { try { _engine.GooglePreviews.Prune(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } });
    }

    /// <summary>Asks every row for its sample again; only the rows on screen do anything.</summary>
    private void RefreshGooglePreviews()
    {
        _googleWanted.Clear();
        if (GoogleList.ItemsSource is IEnumerable<GoogleItem> items) foreach (var item in items) item.RefreshPreview();
    }

    private string GooglePreviewPath(GoogleItem item)
    {
        var previews = _engine.GooglePreviews;
        if (previews.Cached(item.FamilyName, GoogleSampleText, item.PreviewStyle) is { } path) return path;
        if (!previews.HasFailed(item.FamilyName, GoogleSampleText, item.PreviewStyle) && _googleWanted.Add(item))
        {
            // Restarting the timer waits for scrolling to pause.
            _googlePump.Stop();
            _googlePump.Start();
        }
        return "";
    }

    private void FetchWantedPreviews()
    {
        _googlePump.Stop();
        string text = GoogleSampleText;
        var wanted = _googleWanted.ToList();
        _googleWanted.Clear();
        if (!GoogleList.IsVisible) return;
        foreach (var item in wanted)
        {
            // A row scrolled out of view has no container any more; it asks again when it comes back.
            if (GoogleList.ItemContainerGenerator.ContainerFromItem(item) is null) continue;
            _ = FetchPreview(item, text);
        }
    }

    private async Task FetchPreview(GoogleItem item, string text)
    {
        string? path = await _engine.GooglePreviews.GetAsync(item.FamilyName, text, item.PreviewStyle, _lifetime.Token);
        if (path is not null && text == GoogleSampleText) item.RefreshPreview();
    }

    private void OnClearGooglePreviews()
    {
        long freed = _engine.GooglePreviews.Clear();
        RefreshGooglePreviews();
        ShowStatus($"Cleared the Google Fonts previews ({freed / 1048576.0:N1} MB). They are fetched again as you scroll.");
    }
}
