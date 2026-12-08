using Ember.Features.Theming;

namespace Ember.Tests;

public class WallpaperTests
{
    [Theory]
    [InlineData("a.mp4", true)]
    [InlineData("A.WEBM", true)]
    [InlineData("a.png", false)]
    [InlineData("mp4", false)]
    [InlineData("", false)]
    public void RecognisesVideos(string name, bool video) => Assert.Equal(video, WallpaperStore.IsVideo(name));

    [Fact]
    public void AcceptsImagesAndVideosUpToTheCap()
    {
        Assert.Null(WallpaperStore.Rejection("a.JPG", 5_000_000));
        Assert.Null(WallpaperStore.Rejection("a.mp4", WallpaperStore.MaxVideoBytes));
    }

    [Fact]
    public void RejectsOversizedVideoNamingBothSizes()
    {
        var message = WallpaperStore.Rejection("a.webm", 250L * 1024 * 1024);
        Assert.Contains("250", message);
        Assert.Contains("200", message);
    }

    [Theory]
    [InlineData("a.mov")]
    [InlineData("a.exe")]
    [InlineData("a")]
    public void RejectsOtherFiles(string name) => Assert.NotNull(WallpaperStore.Rejection(name, 10));
}
