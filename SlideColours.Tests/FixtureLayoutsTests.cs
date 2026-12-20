using SlideColours.Models;

namespace SlideColours.Tests;

public class FixtureLayoutsTests
{
    [Theory]
    [InlineData(null, false, FixtureLayouts.Rgb, 3)]
    [InlineData("", true, FixtureLayouts.DimmerRgb, 4)]
    [InlineData("rgb", true, FixtureLayouts.Rgb, 3)]
    [InlineData("dimmer-rgb", false, FixtureLayouts.DimmerRgb, 4)]
    [InlineData("rgba-dimmer-8", false, FixtureLayouts.RgbaDimmer8, 8)]
    [InlineData("unknown", true, FixtureLayouts.DimmerRgb, 4)]
    public void Normalise_UsesStoredLayoutOrTheOlderDimmerFlag(
        string? layout, bool dimmer, string expected, int channels)
    {
        Assert.Equal(expected, FixtureLayouts.Normalise(layout, dimmer));
        Assert.Equal(channels, FixtureLayouts.ChannelCount(expected));
    }

    [Fact]
    public void FixtureNormalise_WritesLayoutAndClampsTheStartChannel()
    {
        var fixture = new Fixture { StartChannel = 900, Layout = "", HasMasterDimmer = true };
        fixture.Normalise();

        Assert.Equal(512, fixture.StartChannel);
        Assert.Equal(FixtureLayouts.DimmerRgb, fixture.Layout);
        Assert.True(fixture.HasMasterDimmer);
        Assert.Equal(4, fixture.ChannelCount);
    }
}
