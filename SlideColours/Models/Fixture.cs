using System.Text.Json.Serialization;

namespace SlideColours.Models;

/// <summary>
/// Channel orders a light can be patched as. The first two are the layouts Slide Colours has
/// always driven. The third is the 8-channel mode used by RGBA pars such as the Chauvet
/// SlimPAR Quad 6 IRC: red, green, blue, amber, then macro, strobe and mode, with the dimmer last.
/// </summary>
public static class FixtureLayouts
{
    public const string Rgb = "rgb";
    public const string DimmerRgb = "dimmer-rgb";
    public const string RgbaDimmer8 = "rgba-dimmer-8";

    /// <summary>
    /// A stored layout, or the older master-dimmer flag when the settings file predates layouts.
    /// </summary>
    public static string Normalise(string? layout, bool hasMasterDimmer)
    {
        if (layout is Rgb or DimmerRgb or RgbaDimmer8)
            return layout;
        return hasMasterDimmer ? DimmerRgb : Rgb;
    }

    public static int ChannelCount(string layout) => layout switch
    {
        DimmerRgb => 4,
        RgbaDimmer8 => 8,
        _ => 3,
    };

    public static string Label(string layout) => layout switch
    {
        DimmerRgb => "dimmer",
        RgbaDimmer8 => "RGBA",
        _ => "",
    };
}

/// <summary>
/// One light in the rig: a name the operator recognises ("Left Front") and the DMX channel its
/// colour starts at. Fixtures are addressed by <see cref="Id"/> so a group keeps pointing at the
/// right light after it is renamed or re-patched.
/// </summary>
public class Fixture
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    /// <summary>First DMX channel of the fixture, 1-512. The rest of the layout follows in order.</summary>
    public int StartChannel { get; set; } = 1;

    /// <summary>
    /// <see cref="FixtureLayouts"/> value. Blank in settings saved before layouts existed;
    /// <see cref="Normalise"/> then fills it from <see cref="HasMasterDimmer"/>.
    /// </summary>
    public string Layout { get; set; } = "";

    /// <summary>
    /// True when the channel layout is Dimmer,R,G,B. Kept so settings written before
    /// <see cref="Layout"/> still load, and so an older build still sees the dimmer flag.
    /// </summary>
    public bool HasMasterDimmer { get; set; }

    /// <summary>Layout after filling in a blank value from the older dimmer flag.</summary>
    [JsonIgnore]
    public string ResolvedLayout => FixtureLayouts.Normalise(Layout, HasMasterDimmer);

    /// <summary>Channels this fixture occupies, for overlap warnings in the editor.</summary>
    [JsonIgnore]
    public int ChannelCount => FixtureLayouts.ChannelCount(ResolvedLayout);

    /// <summary>Writes the resolved layout back, and keeps the older dimmer flag in step.</summary>
    public void Normalise()
    {
        StartChannel = Math.Clamp(StartChannel, 1, 512);
        Layout = ResolvedLayout;
        HasMasterDimmer = Layout == FixtureLayouts.DimmerRgb;
    }

    public Fixture Clone() => new()
    {
        Id = Id,
        Name = Name,
        StartChannel = StartChannel,
        Layout = Layout,
        HasMasterDimmer = HasMasterDimmer,
    };

    public string Describe()
    {
        string name = string.IsNullOrWhiteSpace(Name) ? "(unnamed)" : Name;
        int last = StartChannel + ChannelCount - 1;
        string tag = FixtureLayouts.Label(ResolvedLayout);
        return tag.Length == 0
            ? $"{name}  —  ch {StartChannel}-{last}"
            : $"{name}  —  ch {StartChannel}-{last} ({tag})";
    }
}
