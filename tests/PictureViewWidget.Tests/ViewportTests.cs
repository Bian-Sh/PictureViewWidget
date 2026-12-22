using System.Windows;

namespace PictureViewWidget.Tests;

public sealed class ViewportTests
{
    [Theory]
    [InlineData(1, .375, .25)]
    [InlineData(2, .75, .375)]
    [InlineData(-1, .625, .75)]
    [InlineData(4, .25, .625)]
    public void TurningTheViewMapsTheCenterAndKeepsOriginalCoordinatesReversible(int turns, double x, double y)
    {
        var original = new ViewState(2.5, .25, .625);
        var rotated = original.Turn(turns);
        Assert.Equal(new ViewState(original.Zoom, x, y), rotated);
        Assert.Equal(original, rotated.Turn(-turns));
    }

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

    [Theory]
    [InlineData(1600, 400, 270, 480)]
    [InlineData(400, 1600, 600, 300)]
    [InlineData(1600, 900, 400, 400)]
    public void FillAllowsPanningAtDefaultZoomWithoutUncoveringCanvas(double imageWidth, double imageHeight,
        double canvasWidth, double canvasHeight)
    {
        var view = new Viewport();
        var image = new Size(imageWidth, imageHeight);
        var canvas = new Size(canvasWidth, canvasHeight);
        view.Open(image, ViewState.Fit, canvas, fill: true);
        Assert.True(view.CanPan);

        foreach (var direction in new[] { 1, -1 })
        {
            view.Pan(new Vector(direction * 10000, direction * 10000));
            Assert.Equal(1, view.State.Zoom);
            Assert.NotEqual(ViewState.Fit, view.State);
            Assert.True(view.ImageBounds.Left <= .000001 && view.ImageBounds.Right >= canvas.Width - .000001);
            Assert.True(view.ImageBounds.Top <= .000001 && view.ImageBounds.Bottom >= canvas.Height - .000001);
        }

        view.Reset();
        Assert.Equal(ViewState.Fit, view.State);
    }

    [Fact]
    public void ChangingCustomAspectTemporarilyClampsButDoesNotOverwriteTheSavedCenter()
    {
        var view = new Viewport();
        var saved = new ViewState(1, .7, .5);
        view.Open(new Size(1600, 800), saved, new Size(300, 480), fill: true);
        Assert.Equal(saved, view.State);
        view.Resize(new Size(480, 240));
        Assert.Equal(.5, view.State.CenterX);
        view.Resize(new Size(300, 480));
        Assert.Equal(saved, view.State);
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
        var landscape = WindowPlacement.Fit(new Size(1200, 800), PictureLayout(480), anchor, work, 1.25);
        var portrait = WindowPlacement.Fit(new Size(800, 1200), PictureLayout(480), anchor, work, 1.25);
        var smaller = WindowPlacement.Fit(new Size(1200, 800), PictureLayout(320), anchor, work, 1.25);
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
        var constrained = WindowPlacement.Fit(new Size(40, 4000), PictureLayout(480), anchor, work, 1.25);
        Assert.Equal(work.Height, constrained.Height);
        Assert.True(work.Contains(constrained));
    }

    [Fact]
    public void CornerResizeKeepsTheTopLeftAndDerivesHeightFromThePhoto()
    {
        var work = new Rect(-1400, 0, 1400, 1000);
        var origin = new Point(-1000, 170);
        var landscape = WindowPlacement.ResizeFromCorner(new Size(1200, 800), PictureLayout(480), origin, work, 1.25);
        Assert.Equal(origin, landscape.TopLeft);
        Assert.Equal(600, landscape.Width);
        Assert.Equal(Math.Round(400 + WindowPlacement.DockHeight * 1.25), landscape.Height);

        var constrained = WindowPlacement.ResizeFromCorner(new Size(500, 1800), PictureLayout(2000), origin, work, 1.25);
        Assert.Equal(origin, constrained.TopLeft);
        Assert.Equal(work.Right, constrained.Right);
        Assert.Equal(work.Bottom, constrained.Bottom);
    }

    [Theory]
    [InlineData((int)AlbumSizeMode.Square, 1)]
    [InlineData((int)AlbumSizeMode.Landscape, 16d / 9)]
    [InlineData((int)AlbumSizeMode.Portrait, 9d / 16)]
    public void FixedModeKeepsItsCanvasRatioWithinThePhysicalWorkArea(int mode, double ratio)
    {
        const double dpi = 1.25;
        var work = new Rect(-900, 50, 900, 520);
        var anchor = new ScreenAnchor(-410, 500);
        var layout = new AlbumLayout((AlbumSizeMode)mode, new(800, 320));
        var wide = WindowPlacement.Fit(new Size(1200, 50), layout, anchor, work, dpi);
        var tall = WindowPlacement.Fit(new Size(50, 1200), layout, anchor, work, dpi);
        var resized = WindowPlacement.ResizeFromCorner(new Size(1200, 50), layout, new Point(-500, 240), work, dpi);
        Assert.Equal(wide, tall);
        foreach (var rect in new[] { wide, resized })
        {
            Assert.True(work.Contains(rect));
            var canvas = WindowPlacement.CanvasSize(rect, dpi);
            Assert.InRange(Math.Abs(canvas.Width - canvas.Height * ratio) * dpi, 0, 1.5);
        }
    }

    [Fact]
    public void CustomModeUsesIndependentDimensionsRatherThanThePhotoRatio()
    {
        var work = new Rect(0, 0, 1000, 820);
        var photo = new Size(800, 150);
        var layout = new AlbumLayout(AlbumSizeMode.Custom, new(430, 330));
        var before = WindowPlacement.FittedCanvasSize(photo, layout, work, 1);
        var after = WindowPlacement.ResizeFromCorner(photo, layout with { Dimensions = new(430, 273) }, new Point(65, 60), work, 1);
        Assert.Equal(new Size(430, 330), before);
        Assert.Equal(new Size(430, 273), WindowPlacement.CanvasSize(after, 1));
    }

    [Theory]
    [InlineData(-1280, 200, 480, 480)]
    [InlineData(-400, 200, 380, 480)]
    [InlineData(-1900, 40, 1880, 500)]
    public void SizeEditorStaysInsideWorkAreaAndBesidePreviewWhenPossible(double x, double y, double width, double height)
    {
        var work = new Rect(-1920, 0, 1920, 1040);
        var preview = new Rect(x, y, width, height);
        var size = new Size(328, 174);
        var position = WindowPlacement.PlaceEditor(preview, size, work, 12);
        var editor = new Rect(position, size);
        Assert.True(work.Contains(editor));
        Assert.False(preview.IntersectsWith(editor));
    }

    [Fact]
    public void SavedCropSurvivesWidthChangesAndFitScaleDependsOnSourcePixels()
    {
        var work = new Rect(0, 0, 1920, 1080);
        var image = new Size(1200, 800);
        var view = new Viewport();
        var saved = new ViewState(2, .62, .36);
        view.Open(image, saved, WindowPlacement.FittedCanvasSize(image, PictureLayout(480), work, 1));
        var crop = view.VisibleSource;
        Assert.Equal("80%", UiText.ScalePercent(view.Scale));

        view.Open(image, saved, WindowPlacement.FittedCanvasSize(image, PictureLayout(720), work, 1));
        Assert.Equal("120%", UiText.ScalePercent(view.Scale));
        Assert.Equal(crop.X, view.VisibleSource.X, 8);
        Assert.Equal(crop.Y, view.VisibleSource.Y, 8);
        Assert.Equal(crop.Width, view.VisibleSource.Width, 8);
        Assert.Equal(crop.Height, view.VisibleSource.Height, 8);

        var larger = new Size(2400, 1600);
        view.Open(larger, ViewState.Fit, WindowPlacement.FittedCanvasSize(larger, PictureLayout(480), work, 1));
        Assert.Equal("20%", UiText.ScalePercent(view.Scale));
        view.Open(image, ViewState.Fit, WindowPlacement.FittedCanvasSize(image, PictureLayout(480), work, 1));
        Assert.Equal("40%", UiText.ScalePercent(view.Scale));
    }

    private static AlbumLayout PictureLayout(double width) => new(AlbumSizeMode.Picture, new(width, 320));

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
