using NAudio.Midi;
using SlideColours.Models;
using MidiSignal = SlideColours.Models.MidiMessage;

namespace SlideColours.Services;

/// <summary>
/// Listens to one MIDI input and turns matching messages into the same actions as the remote
/// control: recall a scene, or switch DMX output on, off or toggle.
///
/// Two sources. An existing port is whatever Windows already lists — a USB interface, loopMIDI,
/// or the B side of a loopback. The virtual port is the Slide Colours loopback, created here when
/// it doesn't already exist, and listened to on its B side.
/// </summary>
public sealed class MidiControl : IDisposable
{
    private readonly AppSettings _settings;
    private readonly LightingEngine _engine;
    private readonly object _sync = new();

    private MidiIn? _input;
    private string? _status;
    private string _description = "MIDI is off.";

    /// <summary>A problem, or null when MIDI is off or listening.</summary>
    public string? Status => _status;

    /// <summary>What the listener is doing, for the line under the setting. Empty when <see cref="Status"/> is set.</summary>
    public string Description => _description;

    /// <summary>Raised after <see cref="Restart"/>, on the thread that called it.</summary>
    public event Action? StateChanged;

    /// <summary>Every message from the open port, including ones no mapping claims. The MIDI driver thread.</summary>
    public event Action<MidiSignal>? MessageReceived;

    public MidiControl(AppSettings settings, LightingEngine engine)
    {
        _settings = settings;
        _engine = engine;
    }

    public static IReadOnlyList<string> ListInputs()
    {
        var names = new List<string>();
        try
        {
            for (int i = 0; i < MidiIn.NumberOfDevices; i++)
                names.Add(MidiIn.DeviceInfo(i).ProductName);
        }
        catch
        {
            // No MIDI subsystem — the list stays empty and the setting says so.
        }
        return names;
    }

    public void Restart()
    {
        lock (_sync)
        {
            CloseInput();

            string mode = MidiModes.Normalise(_settings.MidiMode);
            if (mode == MidiModes.Off)
            {
                Report(null, "MIDI is off.");
                return;
            }

            string? portName = mode == MidiModes.Virtual ? OpenVirtual() : _settings.MidiPortName?.Trim();
            if (portName == null)
                return; // OpenVirtual already reported why

            if (portName.Length == 0)
            {
                Report("Choose a MIDI port to listen on.", "");
                return;
            }

            int index = FindInput(portName);
            if (index < 0)
            {
                Report($"MIDI input \"{portName}\" isn't available.", "");
                return;
            }

            try
            {
                var input = new MidiIn(index);
                input.MessageReceived += OnMessage;
                input.ErrorReceived += OnError;
                input.Start();
                _input = input;
                Report(null, mode == MidiModes.Virtual
                    ? $"Listening on {MidiLoopback.ListenPortName}. Proclaim sends to {MidiLoopback.SendPortName}."
                    : $"Listening on {portName}.");
            }
            catch (Exception ex)
            {
                Report($"Couldn't open \"{portName}\": {ex.Message}", "");
            }
        }
    }

    /// <summary>The port to open, or null when the virtual port can't be made (status already set).</summary>
    private string? OpenVirtual()
    {
        if (!MidiLoopback.Ensure(out _, out string? error))
        {
            Report(error ?? "Couldn't create the Slide Colours port.", "");
            return null;
        }

        // The new port shows up in WinMM a moment after the service creates it.
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (FindInput(MidiLoopback.ListenPortName) >= 0)
                return MidiLoopback.ListenPortName;
            Thread.Sleep(200);
        }

        Report($"The Slide Colours port was created, but Windows hasn't listed {MidiLoopback.ListenPortName} yet.", "");
        return null;
    }

    public void Dispose()
    {
        lock (_sync)
            CloseInput();
    }

    private void CloseInput()
    {
        MidiIn? input = _input;
        _input = null;
        if (input == null)
            return;

        input.MessageReceived -= OnMessage;
        input.ErrorReceived -= OnError;
        try { input.Stop(); } catch { /* already stopped */ }
        try { input.Dispose(); } catch { /* driver already gone */ }
    }

    private void OnError(object? sender, MidiInMessageEventArgs e)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(sender, _input))
                return;
            Report("The MIDI input stopped.", "");
        }
    }

    private void OnMessage(object? sender, MidiInMessageEventArgs e)
    {
        if (e.MidiEvent is not { } ev || !TryTranslate(ev, out MidiSignal message))
            return;

        try
        {
            MessageReceived?.Invoke(message);
        }
        catch
        {
            // A window that has gone away. The message still drives the lights.
        }

        try
        {
            Apply(message);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("MIDI", ex);
        }
    }

    private void Apply(MidiSignal message)
    {
        // Snapshot: the settings window replaces this list, it doesn't edit it in place.
        MidiMapping[] maps = _settings.MidiMappings.ToArray();
        MidiMapping? match = null;
        foreach (MidiMapping map in maps)
        {
            if (map.Matches(message))
            {
                match = map;
                break;
            }
        }
        if (match == null)
            return;

        switch (match.Action)
        {
            case MidiActions.OutputOn:
                _engine.Enabled = true;
                break;
            case MidiActions.OutputOff:
                _engine.Enabled = false;
                break;
            case MidiActions.OutputToggle:
                _engine.Enabled = !_engine.Enabled;
                break;
            default:
                Scene? scene = _settings.Scenes.ToArray().FirstOrDefault(s => s.Id == match.SceneId);
                if (scene != null)
                    _engine.ApplyScene(scene);
                break;
        }
    }

    /// <summary>
    /// WinMM only stores 32 characters of a port name. A longer name is matched by that prefix.
    /// </summary>
    private static int FindInput(string name)
    {
        for (int i = 0; i < MidiIn.NumberOfDevices; i++)
        {
            string product = MidiIn.DeviceInfo(i).ProductName;
            if (string.Equals(product, name, StringComparison.OrdinalIgnoreCase))
                return i;
            if (product.Length >= 31 && name.StartsWith(product, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static bool TryTranslate(MidiEvent ev, out MidiSignal message)
    {
        switch (ev.CommandCode)
        {
            case MidiCommandCode.NoteOn when ev is NoteEvent on && on.Velocity > 0:
                message = new MidiSignal(MidiKinds.NoteOn, on.Channel, on.NoteNumber);
                return true;
            case MidiCommandCode.NoteOn when ev is NoteEvent zero:
                // A note-on with velocity 0 is how a lot of senders say note-off.
                message = new MidiSignal(MidiKinds.NoteOff, zero.Channel, zero.NoteNumber);
                return true;
            case MidiCommandCode.NoteOff when ev is NoteEvent off:
                message = new MidiSignal(MidiKinds.NoteOff, off.Channel, off.NoteNumber);
                return true;
            case MidiCommandCode.ControlChange when ev is ControlChangeEvent cc:
                message = new MidiSignal(MidiKinds.ControlChange, cc.Channel, (int)cc.Controller);
                return true;
            case MidiCommandCode.PatchChange when ev is PatchChangeEvent patch:
                message = new MidiSignal(MidiKinds.Program, patch.Channel, patch.Patch);
                return true;
            default:
                message = default;
                return false;
        }
    }

    private void Report(string? status, string description)
    {
        _status = status;
        _description = description;
        StateChanged?.Invoke();
    }
}
