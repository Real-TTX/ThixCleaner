using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace ThixCleaner.Controls;

/// <summary>
/// A page that fills its window and scrolls only when the window is too short for it: the page is as high as the window – and higher when the
/// part that takes the rest (the table) would get less than <see cref="MinFillHeight"/>; then the page scrolls and that part keeps its height. In a
/// window of normal size nothing scrolls, the toolbar stays where it is and the table scrolls itself.
/// </summary>
public sealed class FitOrScroll : ScrollViewer
{
    private readonly Control _page;
    private readonly Control _fill;

    /// <param name="page">The page (its rows above and below <paramref name="fill"/> take what they need).</param>
    /// <param name="fill">The part of the page that takes the rest of the height (the table).</param>
    /// <param name="minFillHeight">The least height it keeps.</param>
    public FitOrScroll(Control page, Control fill, double minFillHeight)
    {
        _page = page;
        _fill = fill;
        MinFillHeight = minFillHeight;
        Content = page;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        page.LayoutUpdated += (_, _) => Fit();
    }

    /// <summary>The least height of the part that takes the rest.</summary>
    public double MinFillHeight { get; }

    /// <summary>The look and template of every ScrollViewer of the theme.</summary>
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ViewportProperty)
        {
            Fit();
        }
    }

    /// <summary>
    /// After each layout: the page's height is the window's, or what gives the part that takes the rest exactly its least height when that is more.
    /// The rows above and below it keep their height whatever the page's is, so this settles after a layout or two (a part squeezed to nothing
    /// grows by its least height per layout until it shows).
    /// </summary>
    private void Fit()
    {
        // the room of the window for the page without its margin
        var viewport = Viewport.Height - _page.Margin.Top - _page.Margin.Bottom;
        if (viewport <= 0 || double.IsInfinity(viewport) || double.IsNaN(viewport))
        {
            return;
        }

        var current = double.IsNaN(_page.Height) ? viewport : _page.Height;
        var height = Math.Max(viewport, current + MinFillHeight - _fill.Bounds.Height);
        if (double.IsNaN(_page.Height) || Math.Abs(height - _page.Height) > 0.5)
        {
            _page.Height = height;
        }
    }
}
