using SlideColours.Models;
using SlideColours.Services;

namespace SlideColours.Tests;

public class SlideWatchTests
{
    [Fact]
    public void ClearFromIdleProclaim_DoesNotWipeALiveProPresenterSlide()
    {
        var watch = Create(out _, out _);
        int clears = 0;
        watch.SlideCleared += () => clears++;

        watch.NoteImage(0, [1, 2, 3]);
        watch.NoteClear(1);

        Assert.Equal(0, clears);
    }

    [Fact]
    public void Clear_IsForwardedWhenNoSourceIsShowing()
    {
        var watch = Create(out _, out _);
        int clears = 0;
        watch.SlideCleared += () => clears++;

        watch.NoteImage(0, [1]);
        watch.NoteClear(0);
        watch.NoteClear(0);

        Assert.Equal(1, clears);
    }

    [Fact]
    public void Image_IsForwardedFromEitherSource()
    {
        var watch = Create(out _, out _);
        byte[]? received = null;
        watch.SlideImageReceived += bytes => received = bytes;

        watch.NoteImage(1, [9, 8, 7]);

        Assert.Equal(new byte[] { 9, 8, 7 }, received);
    }

    private static SlideWatch Create(out ProPresenterClient proPresenter, out ProclaimClient proclaim)
    {
        var settings = new AppSettings();
        proPresenter = new ProPresenterClient(settings);
        proclaim = new ProclaimClient(settings);
        return new SlideWatch(proPresenter, proclaim);
    }
}
