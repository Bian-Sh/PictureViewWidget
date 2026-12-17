using System.Windows;

namespace PictureViewWidget.Tests;

public sealed class ViewportTests
{
    [Fact]
    public void FractionalWheelDeltaKeepsSourcePointUnderCursor()
    {
        var view = Create();
        var pointer = new Point(173, 116);
        var source = view.ToSource(pointer);

        Assert.True(view.ZoomAt(pointer, 30));
        Assert.InRange(view.State.Zoom, 1.01, 1.15);
        Assert.Equal(source.X, view.ToSource(pointer).X, 8);
        Assert.Equal(source.Y, view.ToSource(pointer).Y, 8);
    }

    [Fact]
    public void PanAtFitIsIgnoredAndBothEdgesOfZoomedImageStayCovered()
    {
        var view = Create();
        view.Pan(new Vector(100, 100));
        Assert.Equal(ViewState.Fit, view.State);

        view.ZoomAt(new Point(240, 160), 480);
        view.Pan(new Vector(50000, 50000));
        Assert.Equal(0, view.ImageBounds.Left, 8);
        Assert.Equal(0, view.ImageBounds.Top, 8);
        view.Pan(new Vector(-50000, -50000));
        Assert.Equal(480, view.ImageBounds.Right, 8);
        Assert.Equal(320, view.ImageBounds.Bottom, 8);
    }

    [Fact]
    public void PanningNeverExpandsLetterboxOnUncoveredAxis()
    {
        var view = new Viewport();
        view.Open(new Size(400, 1600), ViewState.Fit, new Size(480, 600));
        view.ZoomAt(new Point(240, 300), 120);
        view.Pan(new Vector(4000, -4000));
        Assert.Equal(.5, view.State.CenterX);
        Assert.Equal(240, view.ImageBounds.Left + view.ImageBounds.Width / 2, 8);
        Assert.Equal(600, view.ImageBounds.Bottom, 8);
    }

    [Fact]
    public void BoxZoomContainsSelectionAndRestoresAtNewWindowSize()
    {
        var view = Create();
        var selection = new Rect(220, 110, 120, 80);
        var source = view.ToSource(selection);
        Assert.True(view.ZoomTo(selection));
        Assert.Equal(source, view.VisibleSource);

        var nextView = new Viewport();
        nextView.Open(view.ImageSize, view.State, new Size(720, 480));
        Assert.Equal(view.State, nextView.State);
        Assert.Equal(source.X, nextView.VisibleSource.X, 8);
        Assert.Equal(source.Y, nextView.VisibleSource.Y, 8);
        Assert.False(nextView.ZoomTo(new Rect(10, 10, 4, 4)));
    }

    [Fact]
    public void MapRequiresCropAndIsHiddenAtRealPixelScale()
    {
        var view = Create();
        Assert.False(view.ShowMinimap(1));
        view.Open(new Size(1200, 800), new ViewState(2.5, .5, .5));
        Assert.False(view.ShowMinimap(1));
        Assert.True(view.ShowMinimap(1.25));
    }

    [Fact]
    public void WindowResizeAndPhotoSwitchHoldTheSamePhysicalBottomAnchor()
    {
        var work = new Rect(-1920, 0, 1920, 1080);
        var anchor = new ScreenAnchor(-900, 920);
        var landscape = WindowPlacement.Fit(new Size(1200, 800), 480, anchor, work, 1.25);
        var portrait = WindowPlacement.Fit(new Size(800, 1200), 480, anchor, work, 1.25);
        var smaller = WindowPlacement.Fit(new Size(1200, 800), 320, anchor, work, 1.25);
        foreach (var rect in new[] { landscape, portrait, smaller })
        {
            var actual = WindowPlacement.Anchor(rect, 1.25);
            Assert.InRange(Math.Abs(actual.X - anchor.X), 0, 0.5);
            Assert.InRange(Math.Abs(actual.Y - anchor.Y), 0, 0.5);
            Assert.True(work.Contains(rect));
        }
        Assert.Equal(landscape.Width, portrait.Width);
        Assert.NotEqual(landscape.Height, portrait.Height);
        Assert.Equal(400, smaller.Width);
        var constrained = WindowPlacement.Fit(new Size(40, 4000), 480, anchor, work, 1.25);
        Assert.Equal(work.Height, constrained.Height);
        Assert.True(work.Contains(constrained));
    }

    private static Viewport Create()
    {
        var view = new Viewport();
        view.Open(new Size(1200, 800), ViewState.Fit, new Size(480, 320));
        return view;
    }
}
