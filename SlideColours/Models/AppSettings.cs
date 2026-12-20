using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using SlideColours.Services;

namespace SlideColours.Models;

public class AppSettings
{
    // ProPresenter connection (Preferences -> Network shows the port)
    public string ProPresenterHost { get; set; } = "127.0.0.1";
    public int ProPresenterPort { get; set; } = 64194;

    // Proclaim local remote (Settings -> Remote -> Enable). The port is fixed at 52195.
    // Follow slide only reads; it does not take control, so the remote password is not used.
    public string ProclaimHost { get; set; } = "127.0.0.1";
    public int ProclaimPort { get; set; } = 52195;

    // DMX output
    public string Protocol { get; set; } = "artnet";   // artnet | sacn | enttec | xpress
    public string TargetIp { get; set; } = "";         // blank = broadcast (Art-Net) / multicast (sACN)
    public int Universe { get; set; } = 0;             // Art-Net universes are 0-based, sACN 1-based
    public string ComPort { get; set; } = "COM3";      // Enttec DMX USB Pro only

    // The rig: individual lights, and the groups that give them a colour. Every group runs at once
    // with its own source, so different parts of the stage can behave differently.
    public List<Fixture> Fixtures { get; set; } = new();
    public List<LightGroup> Groups { get; set; } = new();

    /// <summary>
    /// False only until the rig has been set up once. A brand-new install and a settings file from
    /// before groups existed are both false and empty, so those get one starter light. After that
    /// this stays true, and an empty rig — including one the user just reset — stays empty.
    /// </summary>
    public bool RigInitialised { get; set; }

    /// <summary>Saved looks that set every group at once. See <see cref="Scene"/>.</summary>
    public List<Scene> Scenes { get; set; } = new();

    /// <summary>A scene to recall on launch. Blank leaves the groups as they were last left.</summary>
    public string StartupSceneId { get; set; } = "";

    /// <summary>The group the main window's controls act on. Falls back to the first group.</summary>
    public string ActiveGroupId { get; set; } = "";

    /// <summary>
    /// The group to select when the app opens. Blank means "whichever was selected last", which is
    /// how it behaved before this setting existed.
    /// </summary>
    public string StartupGroupId { get; set; } = "";

    // Single-fixture patch from versions before groups existed. Only read during migration.
    public int StartChannel { get; set; } = 1;         // 1-512, first channel of the fixture
    public bool HasMasterDimmer { get; set; } = false; // true = layout is Dimmer,R,G,B; false = R,G,B

    // Screen capture — colour sampled live from a display (the ProPresenter output), so that
    // animated backgrounds drive the lights the way a TV backlight follows the picture.
    public string ColourSource { get; set; } = "slide";  // legacy pre-groups mode; only read by MigrateRig
    public string CaptureDisplay { get; set; } = "";     // DXGI device name, blank = primary display
    public int CaptureFps { get; set; } = 30;            // how often the display is sampled
    public int CaptureSmoothingMs { get; set; } = 400;   // temporal smoothing of the captured colour

    // Music reaction — a group set to "breathe" has its intensity ridden by the bass in the audio
    // feed. Only the intensity: the colour still comes from that group's own source.

    /// <summary>
    /// Which audio input to listen to. Blank means the default playback device, captured as
    /// loopback. Otherwise "render:{id}" for another playback device (loopback again) or
    /// "capture:{id}" for a real input — a line feed from the sound desk, which is what you want.
    /// </summary>
    public string AudioDeviceId { get; set; } = "";

    /// <summary>
    /// Level in dBFS below which the feed counts as silence and the lights settle. This is the
    /// control that keeps talking near an open mic from moving the lights, so it's worth setting
    /// by eye against the meter in Settings.
    /// </summary>
    public int AudioGateDb { get; set; } = -48;

    /// <summary>
    /// How long the level takes to fall back after the music drops, in ms. Higher is calmer. The
    /// rise is deliberately much faster — see <see cref="Services.AudioLevelSource"/>.
    /// </summary>
    public int AudioResponseMs { get; set; } = 400;

    /// <summary>
    /// Top of the bass band, in Hz. Notes above this are left out of the level. 120 is kick and
    /// bass guitar. The bottom of the band stays at 40 Hz. The slider runs from 80 to 200.
    /// </summary>
    public int AudioBandHighHz { get; set; } = 120;

    // Colour behaviour
    public int FadeMs { get; set; } = 800;
    public int BrightnessPercent { get; set; } = 100;
    public int SaturationBoostPercent { get; set; } = 25;
    public bool FullBrightnessColours { get; set; } = true; // normalise so lights are always at full intensity
    public string Fallback { get; set; } = "keep";     // keep | off | white — used when a slide has no real colour

    // Remote control — any program that can send a web request (a Stream Deck, for example) can
    // recall scenes and toggle output over HTTP. Off by default: when on, the listener is
    // reachable from the whole local network.
    public bool RemoteEnabled { get; set; } = false;
    public int RemotePort { get; set; } = 7373;

    /// <summary>Shared secret required as ?key= or an X-Api-Key header. Blank disables the check.</summary>
    public string RemoteKey { get; set; } = "";

    // MIDI — Proclaim lighting signals, and any other note or controller aimed at this app.
    // Off until a port is chosen. "virtual" creates the Slide Colours loopback and listens on its
    // B side; "port" listens on a port that already exists.

    /// <summary>off | port | virtual — see <see cref="MidiModes"/>.</summary>
    public string MidiMode { get; set; } = MidiModes.Off;

    /// <summary>WinMM input name when <see cref="MidiMode"/> is port. Matched by name, not number.</summary>
    public string MidiPortName { get; set; } = "";

    public List<MidiMapping> MidiMappings { get; set; } = new();

    // App behaviour
    public bool StartEnabled { get; set; } = false;
    public bool AutoCheckForUpdates { get; set; } = true; // check GitHub for a newer version on startup
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;

    /// <summary>
    /// How many swatches the pill shows. The main window indexes
    /// <see cref="FavouriteColours"/> directly, so <see cref="MigrateRig"/> guarantees exactly
    /// this many entries however mangled the stored array was.
    /// </summary>
    public const int FavouriteCount = 10;

    private static readonly string[] DefaultFavouriteColours =
    {
        "#FF0000",
        "#00FF00",
        "#0000FF",
        "#FFFF00",
        "#FF00FF",
        "#00FFFF",
        "#FFFFFF",
        "#FF7F00",
        "#7F00FF",
        "#808080"
    };

    public string[] FavouriteColours { get; set; } = (string[])DefaultFavouriteColours.Clone();

    /// <summary>Set from the --settings command-line argument to use a custom settings file.</summary>
    public static string? OverridePath { get; set; }

    // WindowLeft/Top default to NaN, which JSON can only carry as the literal string "NaN"
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlideColours");
    private static string FilePath => OverridePath ?? Path.Combine(Dir, "settings.json");

    /// <summary>
    /// Why startup is not using the settings file, or null when the file was missing (first run)
    /// or loaded cleanly. The pill and a startup message both read this.
    /// </summary>
    public static string? LoadProblem { get; private set; }

    public static AppSettings Load()
    {
        LoadProblem = null;

        if (!File.Exists(FilePath))
        {
            var fresh = new AppSettings();
            fresh.MigrateRig();
            return fresh;
        }

        if (TryRead(FilePath, out var settings, out var error))
        {
            settings.MigrateRig();
            return settings;
        }

        ErrorLog.Write("settings load", error);
        KeepCorruptCopy(FilePath);

        string backup = BackupPath(FilePath);
        if (File.Exists(backup) && TryRead(backup, out settings, out _))
        {
            LoadProblem = "The settings file was damaged. Slide Colours restored the previous copy.";
            settings.MigrateRig();
            return settings;
        }

        LoadProblem = "The settings file couldn't be read. Slide Colours started with default settings, so the lights, groups and scenes from that file are not loaded.";
        settings = new AppSettings();
        settings.MigrateRig();
        return settings;
    }

    private static bool TryRead(string path, out AppSettings settings, out Exception? error)
    {
        settings = null!;
        error = null;
        try
        {
            settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOpts)
                ?? throw new InvalidDataException("The settings file is empty.");
            return true;
        }
        catch (Exception ex)
        {
            error = ex;
            return false;
        }
    }

    private static void KeepCorruptCopy(string path)
    {
        try
        {
            File.Copy(path, path + ".corrupt", overwrite: true);
        }
        catch
        {
            // The damaged file is still in place; failing to copy it aside is not worth a second fault.
        }
    }

    /// <summary>
    /// Normalises the rig, and seeds it on first run. Settings written before groups existed carry a
    /// single patch in <see cref="StartChannel"/>/<see cref="HasMasterDimmer"/>, so that becomes one
    /// fixture in one group keeping whichever source the app was last left in — an existing install
    /// comes back up behaving exactly as it did. An empty rig is only filled in when both lists are
    /// empty, so deleting every light in the editor stays deleted.
    /// </summary>
    public void MigrateRig()
    {
        Fixtures ??= new List<Fixture>();
        Groups ??= new List<LightGroup>();

        // Seed once. A reset, or deleting every light, leaves both lists empty with this flag
        // already set, and that has to stay empty rather than grow a new Stage wash on the next open.
        if (!RigInitialised && Fixtures.Count == 0 && Groups.Count == 0)
        {
            var fixture = new Fixture
            {
                Name = "Stage wash",
                StartChannel = Math.Clamp(StartChannel, 1, 512),
                HasMasterDimmer = HasMasterDimmer,
            };
            fixture.Normalise();
            Fixtures.Add(fixture);
            Groups.Add(new LightGroup
            {
                Name = "All lights",
                FixtureIds = new List<string> { fixture.Id },
                Source = ColourSource == "screen" ? ColourSources.Screen : ColourSources.Slide,
            });
        }
        RigInitialised = true;

        Fixtures.RemoveAll(f => f is null);
        RepairIds(Fixtures, f => f.Id, (f, id) => f.Id = id);
        foreach (var fixture in Fixtures)
        {
            fixture.StartChannel = Math.Clamp(fixture.StartChannel, 1, 512);
            fixture.Normalise();
        }

        Groups.RemoveAll(g => g is null);
        RepairIds(Groups, g => g.Id, (g, id) => g.Id = id);
        foreach (var group in Groups)
        {
            group.FixtureIds ??= new List<string>();
            group.Source = ColourSources.Normalise(group.Source);
            group.Pulse = PulseModes.Normalise(group.Pulse);
            group.PulseDepthPercent = Math.Clamp(group.PulseDepthPercent, 0, 100);
        }

        if (!Groups.Any(g => g.Id == ActiveGroupId))
            ActiveGroupId = Groups.Count > 0 ? Groups[0].Id : "";

        // A startup group that has since been deleted reverts to "last used" rather than pinning
        // the app to a group that no longer exists.
        if (StartupGroupId.Length > 0 && !Groups.Any(g => g.Id == StartupGroupId))
            StartupGroupId = "";

        Scenes ??= new List<Scene>();
        Scenes.RemoveAll(s => s is null);
        RepairIds(Scenes, s => s.Id, (s, id) => s.Id = id);
        foreach (var scene in Scenes)
        {
            scene.Groups ??= new List<SceneGroupState>();
            scene.Groups.RemoveAll(entry => entry is null || !Groups.Any(g => g.Id == entry.GroupId));
            foreach (var entry in scene.Groups)
            {
                entry.Source = ColourSources.Normalise(entry.Source);
                entry.Pulse = PulseModes.Normalise(entry.Pulse);
                entry.PulseDepthPercent = Math.Clamp(entry.PulseDepthPercent, 0, 100);
            }
        }

        if (StartupSceneId.Length > 0 && !Scenes.Any(s => s.Id == StartupSceneId))
            StartupSceneId = "";

        Protocol = NormaliseProtocol(Protocol);
        Universe = ClampUniverse(Protocol, Universe);
        if (ProPresenterPort is < 1 or > 65535)
            ProPresenterPort = 64194;
        if (string.IsNullOrWhiteSpace(ProPresenterHost))
            ProPresenterHost = "127.0.0.1";
        if (string.IsNullOrWhiteSpace(ProclaimHost))
            ProclaimHost = "127.0.0.1";
        if (ProclaimPort is < 1 or > 65535)
            ProclaimPort = 52195;
        if (RemotePort is < 1 or > 65535)
            RemotePort = 7373;

        FadeMs = Math.Max(0, FadeMs);
        BrightnessPercent = Math.Clamp(BrightnessPercent, 0, 100);
        SaturationBoostPercent = Math.Clamp(SaturationBoostPercent, 0, 100);
        Fallback = Fallback is "off" or "white" ? Fallback : "keep";
        CaptureFps = Math.Clamp(CaptureFps, 1, 120);
        CaptureSmoothingMs = Math.Max(0, CaptureSmoothingMs);
        AudioGateDb = Math.Clamp(AudioGateDb, -80, -10);
        AudioResponseMs = Math.Clamp(AudioResponseMs, 50, 2000);
        AudioBandHighHz = Math.Clamp(AudioBandHighHz / 10 * 10, 80, 200);

        MidiMode = MidiModes.Normalise(MidiMode);
        MidiPortName ??= "";
        MidiMappings ??= new List<MidiMapping>();
        MidiMappings.RemoveAll(m => m is null);
        RepairIds(MidiMappings, m => m.Id, (m, id) => m.Id = id);
        foreach (var map in MidiMappings)
            map.Normalise();

        FavouriteColours = NormaliseFavourites(FavouriteColours);
    }

    /// <summary>
    /// Gives every item a unique id. The first holder of a duplicated id keeps it, so groups and
    /// scenes that already pointed at that id stay attached to the original light or group.
    /// </summary>
    private static void RepairIds<T>(List<T> items, Func<T, string> getId, Action<T, string> setId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            string id = getId(item) ?? "";
            if (id.Length > 0 && seen.Add(id))
                continue;

            string fresh = Guid.NewGuid().ToString("N");
            setId(item, fresh);
            seen.Add(fresh);
        }
    }

    private static string NormaliseProtocol(string? protocol) => protocol switch
    {
        "sacn" or "enttec" or "xpress" or "artnet" => protocol,
        _ => "artnet",
    };

    /// <summary>Art-Net port addresses are 0–32767. sACN universes are 1–63999.</summary>
    public static int ClampUniverse(string protocol, int universe) => protocol == "sacn"
        ? Math.Clamp(universe, 1, 63999)
        : Math.Clamp(universe, 0, 32767);

    /// <summary>
    /// Forces the swatch list to exactly <see cref="FavouriteCount"/> entries, padding from the
    /// defaults. A hand-edited or truncated settings file can carry null, an empty array or a short
    /// one, and the pill builds its buttons by index — so anything else crashes the main window's
    /// constructor, i.e. the app won't start at all.
    /// </summary>
    private static string[] NormaliseFavourites(string[]? stored)
    {
        var result = (string[])DefaultFavouriteColours.Clone();
        for (int i = 0; i < FavouriteCount && i < (stored?.Length ?? 0); i++)
            if (!string.IsNullOrWhiteSpace(stored![i]))
                result[i] = stored[i];
        return result;
    }

    /// <summary>The scene to recall on launch, or null when none is pinned or it no longer exists.</summary>
    [JsonIgnore]
    public Scene? StartupScene =>
        StartupSceneId.Length > 0 ? Scenes.FirstOrDefault(s => s.Id == StartupSceneId) : null;

    /// <summary>The group to select on launch: the pinned one if it's still around, else the last used.</summary>
    public string ResolveStartupGroupId() =>
        StartupGroupId.Length > 0 && Groups.Any(g => g.Id == StartupGroupId)
            ? StartupGroupId
            : ActiveGroupId;

    /// <summary>
    /// Writes settings.json by replacing it in one step, and keeps the previous file as .bak.
    /// A crash mid-write therefore leaves either the old file or the new one, never a truncated mix.
    /// Returns false when the write fails; the in-memory settings are unchanged either way.
    /// </summary>
    public bool Save()
    {
        try
        {
            WriteAtomic(FilePath, JsonSerializer.Serialize(this, JsonOpts));
            return true;
        }
        catch (Exception ex)
        {
            ErrorLog.Write("settings save", ex);
            return false;
        }
    }

    /// <summary>Deep copy for a Settings Cancel snapshot. Uses the same JSON as the settings file.</summary>
    public AppSettings Clone()
    {
        var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, JsonOpts), JsonOpts)
            ?? new AppSettings();
        copy.MigrateRig();
        return copy;
    }

    private static string BackupPath(string path) => path + ".bak";

    /// <summary>
    /// Writes <paramref name="contents"/> to a sibling temp file, then replaces <paramref name="path"/>.
    /// The previous file is kept as .bak when it already exists.
    /// </summary>
    internal static void WriteAtomic(string path, string contents)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmp = path + ".tmp";
        File.WriteAllText(tmp, contents);
        if (File.Exists(path))
            File.Replace(tmp, path, BackupPath(path), ignoreMetadataErrors: true);
        else
            File.Move(tmp, path);
    }

    /// <summary>Where settings are being read from and written to, for the Settings window to show.</summary>
    public static string CurrentFilePath => FilePath;

    /// <summary>
    /// Writes a copy to any path, for backing settings up or moving them to another machine.
    /// Unlike <see cref="Save"/> this reports failures, since the user asked for it explicitly.
    /// </summary>
    public void SaveTo(string path) =>
        WriteAtomic(path, JsonSerializer.Serialize(this, JsonOpts));

    /// <summary>
    /// Reads settings from any path. Throws if the file isn't readable or isn't settings JSON —
    /// the caller reports that rather than silently keeping the old values.
    /// </summary>
    public static AppSettings LoadFrom(string path)
    {
        var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOpts)
            ?? throw new InvalidDataException("That file doesn't contain any Slide Colours settings.");
        loaded.MigrateRig();
        return loaded;
    }

    /// <summary>
    /// Copies every stored value out of <paramref name="other"/> into this instance.
    ///
    /// The engine, the ProPresenter client and the screen capture all hold a reference to one
    /// AppSettings for the life of the app, so loading a file has to overwrite this object rather
    /// than swap in a new one. Reflection over the read/write properties keeps that automatic:
    /// a setting added later is copied without anyone remembering to update this method.
    /// </summary>
    public void CopyFrom(AppSettings other)
    {
        foreach (var property in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (property.CanRead && property.CanWrite)
                property.SetValue(this, property.GetValue(other));
    }

    /// <summary>
    /// Copies only the chosen sections out of <paramref name="other"/>. Unchecked sections stay
    /// as they are. After a partial copy the rig is migrated and membership that no longer
    /// points at a light or group on this machine is dropped.
    /// </summary>
    public void CopySections(AppSettings other, SettingsSections sections)
    {
        if (sections == SettingsSections.None)
            return;

        if (sections == SettingsSections.All)
        {
            CopyFrom(other);
            return;
        }

        if (sections.HasFlag(SettingsSections.Lights))
        {
            Fixtures = other.Fixtures;
            RigInitialised = true;
            StartChannel = other.StartChannel;
            HasMasterDimmer = other.HasMasterDimmer;
            ColourSource = other.ColourSource;
        }

        if (sections.HasFlag(SettingsSections.Groups))
        {
            Groups = other.Groups;
            ActiveGroupId = other.ActiveGroupId;
            StartupGroupId = other.StartupGroupId;
        }

        if (sections.HasFlag(SettingsSections.Scenes))
        {
            Scenes = other.Scenes;
            StartupSceneId = other.StartupSceneId;
        }

        if (sections.HasFlag(SettingsSections.Output))
        {
            Protocol = other.Protocol;
            TargetIp = other.TargetIp;
            Universe = other.Universe;
            ComPort = other.ComPort;
        }

        if (sections.HasFlag(SettingsSections.Colour))
        {
            FadeMs = other.FadeMs;
            BrightnessPercent = other.BrightnessPercent;
            SaturationBoostPercent = other.SaturationBoostPercent;
            FullBrightnessColours = other.FullBrightnessColours;
            Fallback = other.Fallback;
            FavouriteColours = other.FavouriteColours;
        }

        if (sections.HasFlag(SettingsSections.Startup))
            StartEnabled = other.StartEnabled;

        if (sections.HasFlag(SettingsSections.Screen))
        {
            CaptureDisplay = other.CaptureDisplay;
            CaptureFps = other.CaptureFps;
            CaptureSmoothingMs = other.CaptureSmoothingMs;
        }

        if (sections.HasFlag(SettingsSections.Audio))
        {
            AudioDeviceId = other.AudioDeviceId;
            AudioGateDb = other.AudioGateDb;
            AudioResponseMs = other.AudioResponseMs;
            AudioBandHighHz = other.AudioBandHighHz;
        }

        if (sections.HasFlag(SettingsSections.ProPresenter))
        {
            ProPresenterHost = other.ProPresenterHost;
            ProPresenterPort = other.ProPresenterPort;
        }

        if (sections.HasFlag(SettingsSections.Proclaim))
        {
            ProclaimHost = other.ProclaimHost;
            ProclaimPort = other.ProclaimPort;
        }

        if (sections.HasFlag(SettingsSections.Midi))
        {
            MidiMode = other.MidiMode;
            MidiPortName = other.MidiPortName;
            MidiMappings = other.MidiMappings;
        }

        if (sections.HasFlag(SettingsSections.Remote))
        {
            RemoteEnabled = other.RemoteEnabled;
            RemotePort = other.RemotePort;
            RemoteKey = other.RemoteKey;
        }

        if (sections.HasFlag(SettingsSections.Updates))
            AutoCheckForUpdates = other.AutoCheckForUpdates;

        MigrateRig();
        foreach (var group in Groups)
            group.FixtureIds.RemoveAll(id => Fixtures.All(f => f.Id != id));
    }
}
