namespace PictureViewWidget.Tests;

public sealed class AlbumFileActionsTests
{
    [Theory]
    [InlineData(@"D:\Albums\Travel\image.webp", true)]
    [InlineData(@"D:\Albums\Travel\nested\image.png", true)]
    [InlineData(@"D:\Albums\Traveler\image.png", false)]
    [InlineData(@"D:\Albums\Travel\..\image.png", false)]
    [InlineData(@"E:\Other\image.png", false)]
    [InlineData(@"image.png", false)]
    public void OnlyPathsInsideTheSelectedAlbumAreEligible(string path, bool allowed)
    {
        Assert.Equal(allowed, AlbumFileActions.IsInsideAlbum(@"D:\Albums\Travel", path));
    }

    [Fact]
    public void ShellCallbackRejectsPermanentOperationsAndRequiresARecycledItem()
    {
        var progress = new AlbumRecycleProgress();
        Assert.True(progress.PreDeleteItem(0, 0) < 0);
        Assert.Equal(0, progress.PreDeleteItem(0x80, 0));

        progress.PostDeleteItem(0x80, 0, 0, 0);
        Assert.False(progress.Recycled);
        progress.PostDeleteItem(0x80, 0, -1, 1);
        Assert.False(progress.Recycled);
        progress.PostDeleteItem(0x80, 0, 0, 1);
        Assert.True(progress.Recycled);
    }
}
