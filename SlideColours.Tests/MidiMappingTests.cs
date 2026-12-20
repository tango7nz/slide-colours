using SlideColours.Models;

namespace SlideColours.Tests;

public class MidiMappingTests
{
    [Fact]
    public void Matches_HonoursKindNumberAndAnyChannel()
    {
        var map = new MidiMapping
        {
            Kind = MidiKinds.NoteOn,
            Channel = 0,
            Number = 60,
        };

        Assert.True(map.Matches(new MidiMessage(MidiKinds.NoteOn, 3, 60)));
        Assert.False(map.Matches(new MidiMessage(MidiKinds.NoteOff, 3, 60)));
        Assert.False(map.Matches(new MidiMessage(MidiKinds.NoteOn, 3, 61)));
    }

    [Fact]
    public void Matches_RequiresTheChosenChannel()
    {
        var map = new MidiMapping { Channel = 2, Number = 10, Kind = MidiKinds.ControlChange };
        map.Normalise();

        Assert.True(map.Matches(new MidiMessage(MidiKinds.ControlChange, 2, 10)));
        Assert.False(map.Matches(new MidiMessage(MidiKinds.ControlChange, 1, 10)));
    }

    [Fact]
    public void Normalise_ClampsAndFallsBackUnknownValues()
    {
        var map = new MidiMapping
        {
            Kind = "sysex",
            Action = "blackout",
            Channel = 99,
            Number = -4,
            SceneId = null!,
        };
        map.Normalise();

        Assert.Equal(MidiKinds.NoteOn, map.Kind);
        Assert.Equal(MidiActions.Scene, map.Action);
        Assert.Equal(16, map.Channel);
        Assert.Equal(0, map.Number);
        Assert.Equal("", map.SceneId);
    }
}
