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
    public void MinimapPreviewKeepsVisibleSizeWithoutChangingTheViewUntilCommit()
    {
        var view = Create();
        view.Open(view.ImageSize, new ViewState(2, .5, .5));
        var before = view.VisibleSource;
        var pointer = new Point(800, 500);

        var preview = view.PreviewAt(pointer);
        Assert.Equal(before.Size, preview.Size);
        Assert.Equal(before, view.VisibleSource);
        Assert.Equal(new Point(500, 300), preview.Location);

        Assert.True(view.CenterOn(pointer));
        Assert.Equal(preview, view.VisibleSource);
        Assert.Equal(2, view.State.Zoom);
        Assert.False(view.CenterOn(pointer));
    }

    [Fact]
    public void MinimapPreviewClampsToImageEdgesAndCannotPanAnEntirelyVisibleAxis()
    {
        var view = new Viewport();
        view.Open(new Size(400, 1600), new ViewState(2, .5, .5), new Size(480, 600));

        var start = view.PreviewAt(new Point(-70, -300));
        var end = view.PreviewAt(new Point(900, 2200));
        Assert.Equal(new Rect(0, 0, 400, 800), start);
        Assert.Equal(new Rect(0, 800, 400, 800), end);
        Assert.True(view.CenterOn(new Point(900, 2200)));
        Assert.Equal(end, view.VisibleSource);
        Assert.Equal(.5, view.State.CenterX);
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

    [Fact]
    public void CornerResizeKeepsTheTopLeftAndDerivesHeightFromThePhoto()
    {
        var work = new Rect(-1400, 0, 1400, 1000);
        var origin = new Point(-1000, 170);
        var landscape = WindowPlacement.ResizeFromCorner(new Size(1200, 800), 480, origin, work, 1.25);
        Assert.Equal(origin, landscape.TopLeft);
        Assert.Equal(600, landscape.Width);
        Assert.Equal(Math.Round(400 + WindowPlacement.DockHeight * 1.25), landscape.Height);

        var constrained = WindowPlacement.ResizeFromCorner(new Size(500, 1800), 2000, origin, work, 1.25);
        Assert.Equal(origin, constrained.TopLeft);
        Assert.Equal(work.Right, constrained.Right);
        Assert.Equal(work.Bottom, constrained.Bottom);
    }

    [Fact]
    public void SavedCropSurvivesWidthChangesAndFitScaleDependsOnSourcePixels()
    {
        var work = new Rect(0, 0, 1920, 1080);
        var image = new Size(1200, 800);
        var view = new Viewport();
        var saved = new ViewState(2, .62, .36);
        view.Open(image, saved, WindowPlacement.FittedCanvasSize(image, 480, work, 1));
        var crop = view.VisibleSource;
        Assert.Equal("80%", UiText.ScalePercent(view.Scale));

        view.Open(image, saved, WindowPlacement.FittedCanvasSize(image, 720, work, 1));
        Assert.Equal("120%", UiText.ScalePercent(view.Scale));
        Assert.Equal(crop.X, view.VisibleSource.X, 8);
        Assert.Equal(crop.Y, view.VisibleSource.Y, 8);
        Assert.Equal(crop.Width, view.VisibleSource.Width, 8);
        Assert.Equal(crop.Height, view.VisibleSource.Height, 8);

        var larger = new Size(2400, 1600);
        view.Open(larger, ViewState.Fit, WindowPlacement.FittedCanvasSize(larger, 480, work, 1));
        Assert.Equal("20%", UiText.ScalePercent(view.Scale));
        view.Open(image, ViewState.Fit, WindowPlacement.FittedCanvasSize(image, 480, work, 1));
        Assert.Equal("40%", UiText.ScalePercent(view.Scale));
    }

    [Fact]
    public void FullscreenCoverageUsesPhysicalMonitorBoundsRatherThanWorkArea()
    {
        var monitor = new Rect(-1920, 0, 1920, 1080);
        Assert.True(WindowPlacement.CoversScreen(monitor, monitor));
        Assert.True(WindowPlacement.CoversScreen(new Rect(-1919, 1, 1918, 1078), monitor));
        Assert.False(WindowPlacement.CoversScreen(new Rect(-1920, 0, 1920, 1040), monitor));
        Assert.False(WindowPlacement.CoversScreen(new Rect(0, 0, 1920, 1080), monitor));
        Assert.False(WindowPlacement.CoversScreen(Rect.Empty, monitor));
    }

    private static Viewport Create()
    {
        var view = new Viewport();
        view.Open(new Size(1200, 800), ViewState.Fit, new Size(480, 320));
        return view;
    }
}
