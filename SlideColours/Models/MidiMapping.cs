namespace SlideColours.Models;

/// <summary>
/// One incoming MIDI message, and what it should do. Proclaim's lighting signal is a note, a
/// control change or (less often) a program change; this is the same idea as one remote-control
/// URL, aimed at a message instead of an address.
/// </summary>
public class MidiMapping
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>noteon | noteoff | cc | program — see <see cref="MidiKinds"/>.</summary>
    public string Kind { get; set; } = MidiKinds.NoteOn;

    /// <summary>1–16, or 0 to match every channel.</summary>
    public int Channel { get; set; }

    /// <summary>Note, controller or program number, 0–127.</summary>
    public int Number { get; set; }

    /// <summary>scene | output-on | output-off | output-toggle — see <see cref="MidiActions"/>.</summary>
    public string Action { get; set; } = MidiActions.Scene;

    /// <summary>Scene to recall when <see cref="Action"/> is scene. Ignored otherwise.</summary>
    public string SceneId { get; set; } = "";

    public void Normalise()
    {
        Kind = MidiKinds.Normalise(Kind);
        Action = MidiActions.Normalise(Action);
        Channel = Math.Clamp(Channel, 0, 16);
        Number = Math.Clamp(Number, 0, 127);
        SceneId ??= "";
    }

    public bool Matches(MidiMessage message) =>
        Kind == message.Kind
        && (Channel == 0 || Channel == message.Channel)
        && Number == message.Number;

    public MidiMapping Clone() => new()
    {
        Id = Id,
        Kind = Kind,
        Channel = Channel,
        Number = Number,
        Action = Action,
        SceneId = SceneId,
    };
}

public static class MidiModes
{
    public const string Off = "off";
    public const string Port = "port";
    public const string Virtual = "virtual";

    public static string Normalise(string? mode) => mode switch
    {
        Port => Port,
        Virtual => Virtual,
        _ => Off,
    };
}

public static class MidiKinds
{
    public const string NoteOn = "noteon";
    public const string NoteOff = "noteoff";
    public const string ControlChange = "cc";
    public const string Program = "program";

    public static string Normalise(string? kind) => kind switch
    {
        NoteOff => NoteOff,
        ControlChange => ControlChange,
        Program => Program,
        _ => NoteOn,
    };

    public static string Label(string kind) => kind switch
    {
        NoteOff => "Note off",
        ControlChange => "Control change",
        Program => "Program change",
        _ => "Note on",
    };
}

public static class MidiActions
{
    public const string Scene = "scene";
    public const string OutputOn = "output-on";
    public const string OutputOff = "output-off";
    public const string OutputToggle = "output-toggle";

    public static string Normalise(string? action) => action switch
    {
        OutputOn => OutputOn,
        OutputOff => OutputOff,
        OutputToggle => OutputToggle,
        _ => Scene,
    };

    public static string Label(string action) => action switch
    {
        OutputOn => "Output on",
        OutputOff => "Output off",
        OutputToggle => "Output toggle",
        _ => "Recall scene",
    };
}

/// <summary>A short MIDI message, already turned into the numbers a mapping compares.</summary>
public readonly record struct MidiMessage(string Kind, int Channel, int Number)
{
    public string Describe() => Kind switch
    {
        MidiKinds.NoteOff => $"Note off, channel {Channel}, note {Number}",
        MidiKinds.ControlChange => $"Control change, channel {Channel}, controller {Number}",
        MidiKinds.Program => $"Program change, channel {Channel}, program {Number}",
        _ => $"Note on, channel {Channel}, note {Number}",
    };
}
