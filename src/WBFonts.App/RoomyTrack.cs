using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace WBFonts.App;

/// <summary>
/// A scroll bar track whose thumb never gets smaller than <see cref="MinThumbLength"/>. WPF's own track sizes the thumb by
/// how much of the list is in view, so in a list of thousands of fonts it shrinks to a few pixels and is hard to grab.
/// This track lays the thumb out at a usable size and maps dragging over the remaining length, so the ends still reach
/// the top and bottom of the list.
/// </summary>
public sealed class RoomyTrack : Track
{
    public static readonly DependencyProperty MinThumbLengthProperty = DependencyProperty.Register(nameof(MinThumbLength), typeof(double),
        typeof(RoomyTrack), new FrameworkPropertyMetadata(40.0, FrameworkPropertyMetadataOptions.AffectsArrange));

    public double MinThumbLength { get => (double)GetValue(MinThumbLengthProperty); set => SetValue(MinThumbLengthProperty, value); }

    private double _density = double.NaN; // value per pixel of thumb travel
    private double _thumbLength;

    private bool Vertical => Orientation == Orientation.Vertical;

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        double range = Math.Max(0, Maximum - Minimum);
        if (double.IsNaN(ViewportSize) || range <= 0 || Thumb is null) { _density = double.NaN; return base.ArrangeOverride(arrangeSize); }

        // WPF's track hides itself while there is nothing to scroll and shows itself again in its own layout, which this replaces.
        if (Visibility != Visibility.Visible) SetCurrentValue(VisibilityProperty, Visibility.Visible);
        double trackLength = Vertical ? arrangeSize.Height : arrangeSize.Width;
        double viewport = Math.Max(0, ViewportSize);
        double thumb = trackLength * viewport / (viewport + range);
        thumb = Math.Min(trackLength, Math.Max(thumb, Math.Min(MinThumbLength, trackLength / 2)));
        double travel = Math.Max(0, trackLength - thumb);
        double offset = Math.Clamp(Value - Minimum, 0, range);
        double before = travel * offset / range, after = travel - before;
        _density = travel > 0 ? range / travel : double.NaN;
        _thumbLength = thumb;

        // A vertical scroll bar's track is reversed so its value grows downwards: page-up (decrease) is above the thumb.
        bool decreaseFirst = Vertical ? IsDirectionReversed : !IsDirectionReversed;
        double first = decreaseFirst ? before : after, last = decreaseFirst ? after : before;
        var firstButton = decreaseFirst ? DecreaseRepeatButton : IncreaseRepeatButton;
        var lastButton = decreaseFirst ? IncreaseRepeatButton : DecreaseRepeatButton;
        Rect Slot(double at, double length) => Vertical ? new Rect(0, at, arrangeSize.Width, length) : new Rect(at, 0, length, arrangeSize.Height);
        firstButton?.Arrange(Slot(0, first));
        Thumb.Arrange(Slot(first, thumb));
        lastButton?.Arrange(Slot(first + thumb, last));
        return arrangeSize;
    }

    public override double ValueFromDistance(double horizontal, double vertical)
    {
        if (double.IsNaN(_density)) return base.ValueFromDistance(horizontal, vertical);
        double scale = IsDirectionReversed ? -1 : 1;
        return Vertical ? -1 * scale * vertical * _density : scale * horizontal * _density;
    }

    public override double ValueFromPoint(Point pt)
    {
        if (double.IsNaN(_density)) return base.ValueFromPoint(pt);
        // The value that puts the thumb's middle under the point.
        double along = (Vertical ? pt.Y : pt.X) - _thumbLength / 2;
        double length = Vertical ? RenderSize.Height : RenderSize.Width;
        bool decreaseFirst = Vertical ? IsDirectionReversed : !IsDirectionReversed;
        double fromDecrease = decreaseFirst ? along : length - _thumbLength - along;
        return Math.Clamp(Minimum + fromDecrease * _density, Minimum, Maximum);
    }
}
