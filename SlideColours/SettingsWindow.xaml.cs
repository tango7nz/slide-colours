using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Microsoft.Win32;
using SlideColours.Models;
using SlideColours.Services;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfComboBoxItem = System.Windows.Controls.ComboBoxItem;
using WpfMessageBox = System.Windows.MessageBox;

namespace SlideColours;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly LightingEngine _engine;
    private readonly SlideWatch _slides;
    private readonly ScreenColourSource _screen;
    private readonly AudioLevelSource _audio;
    private readonly UpdateService _update;
    private readonly RemoteControlServer _remote;
    private readonly MidiControl _midi;
    private bool _loaded;
    private bool _suspendMidi;

    public SettingsWindow(AppSettings settings, LightingEngine engine, SlideWatch slides,
        ScreenColourSource screen, AudioLevelSource audio, UpdateService update, RemoteControlServer remote,
        MidiControl midi)
    {
        _settings = settings;
        _engine = engine;
        _slides = slides;
        _screen = screen;
        _audio = audio;
        _update = update;
        _remote = remote;
        _midi = midi;

        InitializeComponent();
        // The list selects its first row while the window is built. Show that page again here in
        // case the selection happened before the pages existed.
        if (CategoryList.SelectedIndex < 0)
            CategoryList.SelectedIndex = 0;
        else if (CategoryList.SelectedItem is ListBoxItem selected && selected.Tag is string key)
            ShowCategory(key);

        StartAudioMeter();

        VersionText.Text = $"Current version: {UpdateService.CurrentVersion.ToString(3)}";
        ShowUpdateState(_update.Available);
        ShowSettingsFilePath();
        LoadFromSettings();

        // Once, not inside LoadFromSettings: that method runs again when a settings file is
        // loaded, and a second subscription would handle every MIDI message twice.
        _engine.TestFixtureChanged += OnTestFixtureChanged;
        _midi.StateChanged += OnMidiStateChanged;
        _midi.MessageReceived += OnMidiMessage;
        Closed += (_, _) =>
        {
            // Without the name readout a running chase is just unexplained flashing, so stop it.
            _engine.TestFixtureChanged -= OnTestFixtureChanged;
            _midi.StateChanged -= OnMidiStateChanged;
            _midi.MessageReceived -= OnMidiMessage;
            _engine.StopPatchTest();
        };
    }

    private void CategoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PageOutput == null)
            return;

        if (CategoryList.SelectedItem is not ListBoxItem item || item.Tag is not string key)
        {
            if (CategoryList.SelectedIndex < 0 && CategoryList.Items.Count > 0)
                CategoryList.SelectedIndex = 0;
            return;
        }

        ShowCategory(key);
    }

    /// <summary>
    /// Save checks boxes on pages the user may not be looking at. Land on that page first, so the
    /// message refers to something on screen.
    /// </summary>
    private void SelectCategory(string key)
    {
        foreach (var entry in CategoryList.Items)
        {
            if (entry is ListBoxItem item && (string?)item.Tag == key)
            {
                CategoryList.SelectedItem = item;
                item.BringIntoView();
                return;
            }
        }
    }

    private void ShowCategory(string key)
    {
        foreach (var (pageKey, page) in CategoryPages())
            page.Visibility = pageKey == key ? Visibility.Visible : Visibility.Collapsed;

        CategoryTitle.Text = key switch
        {
            "Output" => "DMX output",
            "Lights" => "Lights, groups & scenes",
            "Colour" => "Colour behaviour",
            "Startup" => "Startup",
            "Screen" => "Follow screen",
            "Music" => "Breathe",
            "ProPresenter" => "ProPresenter",
            "Proclaim" => "Proclaim",
            "MIDI" => "MIDI",
            "Remote" => "Remote control",
            "Updates" => "Updates",
            "File" => "Settings file",
            _ => "",
        };

        PageScroller?.ScrollToVerticalOffset(0);
    }

    private (string Key, UIElement Page)[] CategoryPages() =>
    [
        ("Output", PageOutput),
        ("Lights", PageLights),
        ("Colour", PageColour),
        ("Startup", PageStartup),
        ("Screen", PageScreen),
        ("Music", PageMusic),
        ("ProPresenter", PageProPresenter),
        ("Proclaim", PageProclaim),
        ("MIDI", PageMidi),
        ("Remote", PageRemote),
        ("Updates", PageUpdates),
        ("File", PageFile),
    ];

    /// <summary>
    /// Pushes every value from <see cref="_settings"/> into the controls. Called on open and again
    /// after a settings file is loaded, so the dialog can't drift out of step with what's stored.
    /// </summary>
    private void LoadFromSettings()
    {
        _loaded = false;

        AutoCheckUpdatesCheck.IsChecked = _settings.AutoCheckForUpdates;

        HostBox.Text = _settings.ProPresenterHost;
        PortBox.Text = _settings.ProPresenterPort.ToString();
        ProclaimHostBox.Text = _settings.ProclaimHost;
        ProclaimPortBox.Text = _settings.ProclaimPort.ToString();

        SelectByTag(ProtocolBox, _settings.Protocol);
        TargetIpBox.Text = _settings.TargetIp;
        UniverseBox.Text = _settings.Universe.ToString();
        RefreshRigSummary();

        ComPortBox.Items.Clear();
        foreach (var name in SerialPort.GetPortNames().Distinct().OrderBy(n => n))
            ComPortBox.Items.Add(name);
        ComPortBox.Text = _settings.ComPort;

        PopulateDisplays();
        SmoothingBox.Text = _settings.CaptureSmoothingMs.ToString();
        SelectByTag(CaptureFpsBox, _settings.CaptureFps.ToString(), "30");

        PopulateAudioDevices();
        AudioBandSlider.Value = Math.Clamp(_settings.AudioBandHighHz / 10 * 10, 80, 200);
        AudioGateSlider.Value = Math.Clamp(_settings.AudioGateDb, -80, -20);
        SelectByTag(AudioResponseBox, _settings.AudioResponseMs.ToString(), "400");

        FadeBox.Text = _settings.FadeMs.ToString();
        BrightnessSlider.Value = _settings.BrightnessPercent;
        SaturationSlider.Value = _settings.SaturationBoostPercent;
        FullBrightnessCheck.IsChecked = _settings.FullBrightnessColours;
        SelectByTag(FallbackBox, _settings.Fallback);
        StartEnabledCheck.IsChecked = _settings.StartEnabled;
        PopulateStartupGroups();
        PopulateStartupScenes();

        RemoteEnabledCheck.IsChecked = _settings.RemoteEnabled;
        RemotePortBox.Text = _settings.RemotePort.ToString();
        RemoteKeyBox.Text = _settings.RemoteKey;

        LoadMidi();

        _loaded = true;
        UpdateSliderLabels();
        UpdateProtocolFields();
        UpdateRemoteFields();
    }

    private static void SelectByTag(WpfComboBox box, string tag, string? fallbackTag = null)
    {
        foreach (WpfComboBoxItem item in box.Items)
        {
            if ((string)item.Tag == tag)
            {
                box.SelectedItem = item;
                return;
            }
        }
        if (fallbackTag != null)
            SelectByTag(box, fallbackTag);
        else
            box.SelectedIndex = 0;
    }

    /// <summary>
    /// Lists the displays DXGI can capture. A blank tag means "whichever is primary", so the
    /// setting still works if monitors are re-arranged.
    /// </summary>
    private void PopulateDisplays()
    {
        CaptureDisplayBox.Items.Clear();
        CaptureDisplayBox.Items.Add(new WpfComboBoxItem { Tag = "", Content = "Main display (primary screen)" });

        foreach (var display in DesktopDuplicator.List())
            CaptureDisplayBox.Items.Add(new WpfComboBoxItem { Tag = display.DeviceName, Content = display.Label });

        // A display saved earlier may be unplugged right now — keep it selectable rather than
        // silently switching them back to the primary screen.
        string saved = _settings.CaptureDisplay;
        if (!string.IsNullOrWhiteSpace(saved)
            && !CaptureDisplayBox.Items.Cast<WpfComboBoxItem>().Any(i => (string)i.Tag == saved))
        {
            CaptureDisplayBox.Items.Add(new WpfComboBoxItem
            {
                Tag = saved,
                Content = MonitorInfo.Describe(saved, "not connected"),
            });
        }

        SelectByTag(CaptureDisplayBox, saved);
    }

    private static string SelectedTag(WpfComboBox box) =>
        (box.SelectedItem as WpfComboBoxItem)?.Tag as string ?? "";

    /// <summary>
    /// Lists the groups that can be pre-selected on launch. A blank tag keeps the old behaviour of
    /// reopening on whichever group was in use when the app was last closed.
    /// </summary>
    /// <param name="keepSelection">
    /// True after editing the rig, where the user's unsaved choice in this box should survive.
    /// False when the settings themselves have just changed underneath us.
    /// </param>
    private void PopulateStartupGroups(bool keepSelection = false)
    {
        string wanted = keepSelection && SelectedTag(StartupGroupBox) is { Length: > 0 } chosen
            ? chosen
            : _settings.StartupGroupId;

        StartupGroupBox.Items.Clear();
        StartupGroupBox.Items.Add(new WpfComboBoxItem { Tag = "", Content = "Last used" });
        foreach (var group in _settings.Groups)
            StartupGroupBox.Items.Add(new WpfComboBoxItem { Tag = group.Id, Content = group.DisplayName });

        SelectByTag(StartupGroupBox, wanted);
    }

    private void ProtocolBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loaded)
            UpdateProtocolFields();
    }

    private void UpdateProtocolFields()
    {
        string protocol = SelectedTag(ProtocolBox);
        bool serial = protocol == "enttec";
        bool xpress = protocol == "xpress";
        var network = !serial && !xpress ? Visibility.Visible : Visibility.Collapsed;
        var com = serial ? Visibility.Visible : Visibility.Collapsed;

        TargetIpLabel.Visibility = network;
        TargetIpPanel.Visibility = network;
        UniverseLabel.Visibility = network;
        UniverseBox.Visibility = network;
        ComPortLabel.Visibility = com;
        ComPortBox.Visibility = com;
        XpressNote.Visibility = xpress ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RemoteEnabled_Changed(object sender, RoutedEventArgs e)
    {
        // Turning it on for the first time mints a key, so the listener is never silently open to
        // the whole network. Clearing the box afterwards is an explicit opt-out.
        if (_loaded && RemoteEnabledCheck.IsChecked == true && RemoteKeyBox.Text.Trim().Length == 0)
            RemoteKeyBox.Text = NewKey();

        if (_loaded)
            UpdateRemoteFields();
    }

    private void RemoteKey_Click(object sender, RoutedEventArgs e)
    {
        RemoteKeyBox.Text = NewKey();
        UpdateRemoteFields();
    }

    private static string NewKey() => Guid.NewGuid().ToString("N")[..12];

    private void UpdateRemoteFields()
    {
        bool on = RemoteEnabledCheck.IsChecked == true;
        RemotePortLabel.IsEnabled = on;
        RemotePortBox.IsEnabled = on;
        RemoteKeyLabel.IsEnabled = on;
        RemoteKeyPanel.IsEnabled = on;

        RemoteHintText.Inlines.Clear();

        if (!on)
        {
            RemoteHintText.Inlines.Add("Off — nothing on the network can control this app. Turn it on to use it with a Stream Deck, or anything else that can send a web request.");
            return;
        }

        string key = RemoteKeyBox.Text.Trim();
        string suffix = key.Length > 0 ? $"?key={key}" : "";
        string port = RemotePortBox.Text.Trim() is { Length: > 0 } p ? p : "7373";
        string url = $"http://{RemoteControlServer.LocalAddress()}:{port}";

        // The key has to be on the index URL too, or the browser just gets a 401.
        string indexUrl = $"{url}/{suffix}";

        RemoteHintText.Inlines.Add("Can be used with a Stream Deck, or anything else that can send a web request.\nOpen ");
        // A half-typed port leaves the text unparseable, so fall back to plain text rather than throw.
        if (Uri.TryCreate(indexUrl, UriKind.Absolute, out var uri))
        {
            var link = new Hyperlink(new Run(indexUrl)) { NavigateUri = uri };
            link.RequestNavigate += Hyperlink_RequestNavigate;
            RemoteHintText.Inlines.Add(link);
        }
        else
        {
            RemoteHintText.Inlines.Add(indexUrl);
        }

        RemoteHintText.Inlines.Add(" in a browser for the list of URLs to copy into that program.\n");
        RemoteHintText.Inlines.Add($"Recall a scene with {url}/scene/YourSceneName{suffix}");
        if (key.Length == 0)
            RemoteHintText.Inlines.Add("\n\nNo access key: anyone on this network can control the lights.");
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loaded)
            UpdateSliderLabels();
    }

    private void UpdateSliderLabels()
    {
        BrightnessValue.Text = $"{(int)BrightnessSlider.Value}%";
        SaturationValue.Text = $"{(int)SaturationSlider.Value}%";
        AudioBandValue.Text = $"{(int)AudioBandSlider.Value} Hz";
        AudioGateValue.Text = $"{(int)AudioGateSlider.Value} dB";
    }

    /// <summary>
    /// Lists the audio inputs, with the default playback device first as the one entry guaranteed
    /// to exist. A device saved earlier may be unplugged right now — a USB interface that isn't
    /// switched on yet — so it stays selectable rather than silently reverting.
    /// </summary>
    private void PopulateAudioDevices()
    {
        AudioDeviceBox.Items.Clear();
        AudioDeviceBox.Items.Add(new WpfComboBoxItem { Tag = "", Content = "Default playback device (what this PC plays)" });

        foreach (var device in AudioLevelSource.List())
            AudioDeviceBox.Items.Add(new WpfComboBoxItem { Tag = device.Id, Content = device.Label });

        string saved = _settings.AudioDeviceId;
        if (!string.IsNullOrWhiteSpace(saved)
            && !AudioDeviceBox.Items.Cast<WpfComboBoxItem>().Any(i => (string)i.Tag == saved))
        {
            AudioDeviceBox.Items.Add(new WpfComboBoxItem { Tag = saved, Content = "Saved device (not connected)" });
        }

        SelectByTag(AudioDeviceBox, saved);
    }

    /// <summary>
    /// Switching device takes effect straight away rather than on Save, because the whole point of
    /// the meter below is to try one and watch what it does.
    /// </summary>
    private void AudioDevice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded)
            return;
        _settings.AudioDeviceId = SelectedTag(AudioDeviceBox);
        _audio.Restart();
    }

    /// <summary>
    /// The gate is live for the same reason: you set it by talking near the mic and pushing it up
    /// until the meter stops moving, which needs the change applied as the slider moves.
    /// </summary>
    private void AudioGate_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded)
            return;
        _settings.AudioGateDb = (int)AudioGateSlider.Value;
        UpdateSliderLabels();
    }

    /// <summary>
    /// Hear up to is live for the same reason as the gate: drag it while music plays and the meter
    /// shows what the new top of the band lets through.
    /// </summary>
    private void AudioBand_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_loaded)
            return;
        _settings.AudioBandHighHz = (int)AudioBandSlider.Value;
        UpdateSliderLabels();
    }

    /// <summary>
    /// Runs the meter while this window is open, and forces audio capture on for the duration —
    /// otherwise the gate could only be set after a group was already breathing, which is exactly
    /// the wrong way round.
    /// </summary>
    private void StartAudioMeter()
    {
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33),
        };
        timer.Tick += (_, _) =>
        {
            AudioMeter.Value = _audio.Level * 100;
            ShowAudioStatus(_audio.Status);
        };

        // The device, the band and the gate are applied as they're changed, which means they've
        // already taken effect if the dialog is then cancelled. Remember them so Cancel still means cancel.
        string device = _settings.AudioDeviceId;
        int bandHz = _settings.AudioBandHighHz;
        int gate = _settings.AudioGateDb;

        _audio.SetActive(true);
        timer.Start();

        Closed += (_, _) =>
        {
            timer.Stop();
            if (DialogResult != true)
            {
                _settings.AudioDeviceId = device;
                _settings.AudioBandHighHz = bandHz;
                _settings.AudioGateDb = gate;
                _audio.Restart();
            }
            // Back to only running when a group actually needs it.
            _audio.SetActive(_engine.AudioNeeded);
        };
    }

    private void ShowAudioStatus(string? status)
    {
        if (status == null)
        {
            AudioStatusText.Text = "Listening. Talk near the mic — if the meter moves, raise the gate.";
            AudioStatusText.Foreground = System.Windows.Media.Brushes.Gray;
            return;
        }

        AudioStatusText.Text = status;
        AudioStatusText.Foreground = System.Windows.Media.Brushes.OrangeRed;
    }

    private bool Apply()
    {
        if (!int.TryParse(PortBox.Text.Trim(), out int port) || port < 1 || port > 65535)
        {
            SelectCategory("ProPresenter");
            WpfMessageBox.Show(this, "ProPresenter port must be a number between 1 and 65535.", "Slide Colours");
            return false;
        }

        if (!int.TryParse(ProclaimPortBox.Text.Trim(), out int proclaimPort) || proclaimPort < 1 || proclaimPort > 65535)
        {
            SelectCategory("Proclaim");
            WpfMessageBox.Show(this, "Proclaim port must be a number between 1 and 65535.", "Slide Colours");
            return false;
        }

        string protocol = SelectedTag(ProtocolBox);

        if (!int.TryParse(UniverseBox.Text.Trim(), out int universe))
            universe = _settings.Universe;
        if (protocol == "sacn" && universe < 1)
        {
            SelectCategory("Output");
            WpfMessageBox.Show(this, "sACN universes start at 1.", "Slide Colours");
            return false;
        }

        if (!int.TryParse(FadeBox.Text.Trim(), out int fadeMs) || fadeMs < 0)
            fadeMs = _settings.FadeMs;

        if (!int.TryParse(SmoothingBox.Text.Trim(), out int smoothingMs) || smoothingMs < 0)
            smoothingMs = _settings.CaptureSmoothingMs;
        if (!int.TryParse(SelectedTag(CaptureFpsBox), out int captureFps))
            captureFps = _settings.CaptureFps;

        if (!int.TryParse(RemotePortBox.Text.Trim(), out int remotePort) || remotePort < 1 || remotePort > 65535)
        {
            SelectCategory("Remote");
            WpfMessageBox.Show(this, "The remote control port must be between 1 and 65535.", "Slide Colours");
            return false;
        }

        if (!TryReadMidi(out string midiMode, out string midiPort, out var midiMaps, out string? midiError))
        {
            SelectCategory("MIDI");
            WpfMessageBox.Show(this, midiError, "Slide Colours");
            return false;
        }

        bool endpointChanged = _settings.ProPresenterHost != HostBox.Text.Trim()
                            || _settings.ProPresenterPort != port;
        bool proclaimChanged = _settings.ProclaimHost != ProclaimHostBox.Text.Trim()
                            || _settings.ProclaimPort != proclaimPort;
        bool remoteChanged = _settings.RemoteEnabled != (RemoteEnabledCheck.IsChecked == true)
                          || _settings.RemotePort != remotePort
                          || _settings.RemoteKey != RemoteKeyBox.Text.Trim();
        bool midiChanged = _settings.MidiMode != midiMode
                        || _settings.MidiPortName != midiPort
                        || !MidiMapsEqual(_settings.MidiMappings, midiMaps);
        bool displayChanged = _settings.CaptureDisplay != SelectedTag(CaptureDisplayBox);

        if (!int.TryParse(SelectedTag(AudioResponseBox), out int audioResponseMs))
            audioResponseMs = _settings.AudioResponseMs;

        _settings.ProPresenterHost = HostBox.Text.Trim();
        _settings.ProPresenterPort = port;
        _settings.ProclaimHost = ProclaimHostBox.Text.Trim();
        _settings.ProclaimPort = proclaimPort;
        _settings.Protocol = protocol;
        _settings.TargetIp = TargetIpBox.Text.Trim();
        _settings.Universe = universe;
        _settings.ComPort = ComPortBox.Text.Trim();
        _settings.CaptureDisplay = SelectedTag(CaptureDisplayBox);
        _settings.CaptureSmoothingMs = smoothingMs;
        _settings.CaptureFps = captureFps;
        // Device, band and gate are already live — see AudioDevice_Changed — so only the settle
        // time is new here, and it's read fresh on every buffer.
        _settings.AudioDeviceId = SelectedTag(AudioDeviceBox);
        _settings.AudioBandHighHz = (int)AudioBandSlider.Value;
        _settings.AudioGateDb = (int)AudioGateSlider.Value;
        _settings.AudioResponseMs = audioResponseMs;
        _settings.FadeMs = fadeMs;
        _settings.BrightnessPercent = (int)BrightnessSlider.Value;
        _settings.SaturationBoostPercent = (int)SaturationSlider.Value;
        _settings.FullBrightnessColours = FullBrightnessCheck.IsChecked == true;
        _settings.Fallback = SelectedTag(FallbackBox);
        _settings.RemoteEnabled = RemoteEnabledCheck.IsChecked == true;
        _settings.RemotePort = remotePort;
        _settings.RemoteKey = RemoteKeyBox.Text.Trim();
        _settings.MidiMode = midiMode;
        _settings.MidiPortName = midiPort;
        _settings.MidiMappings = midiMaps;
        _settings.StartEnabled = StartEnabledCheck.IsChecked == true;
        _settings.StartupGroupId = SelectedTag(StartupGroupBox);
        _settings.StartupSceneId = SelectedTag(StartupSceneBox);
        _settings.AutoCheckForUpdates = AutoCheckUpdatesCheck.IsChecked == true;

        _settings.Save();
        _engine.ReloadRig();
        if (endpointChanged)
            _slides.ProPresenter.Reconnect();
        if (proclaimChanged)
            _slides.Proclaim.Reconnect();
        if (displayChanged)
            _screen.Restart();
        if (remoteChanged)
        {
            _remote.Restart();
            if (_remote.Status is { } problem)
                WpfMessageBox.Show(this, problem, "Slide Colours", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        if (midiChanged)
        {
            _midi.Restart();
            if (_midi.Status is { } midiProblem)
                WpfMessageBox.Show(this, midiProblem, "Slide Colours", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        return true;
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        object original = ScanButton.Content;
        ScanButton.Content = "Scanning…";
        try
        {
            var nodes = await ArtNetDiscovery.DiscoverAsync();
            if (nodes.Count == 0)
            {
                WpfMessageBox.Show(this,
                    "No DMX nodes responded to Art-Net discovery.\n\n" +
                    "Check the node is powered on and on the same network, " +
                    "or leave Target IP blank to broadcast.",
                    "Slide Colours");
                return;
            }

            var dialog = new DiscoveryWindow(nodes) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.SelectedIp != null)
                TargetIpBox.Text = dialog.SelectedIp;
        }
        finally
        {
            ScanButton.Content = original;
            ScanButton.IsEnabled = true;
        }
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.TestRunning)
        {
            _engine.StopPatchTest();
            return;
        }

        if (!Apply())
            return;

        if (_settings.Fixtures.Count == 0)
        {
            SelectCategory("Lights");
            WpfMessageBox.Show(this, "Add a light in Settings → Lights, then Lights & groups… first.", "Slide Colours");
            return;
        }

        _engine.RunPatchTest(_settings.Fixtures);
    }

    private void OnTestFixtureChanged(Fixture? fixture) =>
        Dispatcher.BeginInvoke(() => ShowTestFixture(fixture));

    /// <summary>
    /// Names the light currently lit by the patch test, so you can match what's on stage to what's
    /// in the rig. Null means the test has finished or been stopped.
    /// </summary>
    private void ShowTestFixture(Fixture? fixture)
    {
        if (fixture == null)
        {
            TestButton.Content = "Test lights";
            TestStatusText.Text = "";
            return;
        }

        int position = _settings.Fixtures.FindIndex(f => f.Id == fixture.Id) + 1;
        string where = position > 0 && _settings.Fixtures.Count > 1
            ? $"  ({position} of {_settings.Fixtures.Count})"
            : "";
        TestButton.Content = "Stop test";
        TestStatusText.Text = $"Lighting: {fixture.Name}{where}";
    }

    /// <param name="keepSelection">See <see cref="PopulateStartupGroups"/>.</param>
    private void PopulateStartupScenes(bool keepSelection = false)
    {
        string wanted = keepSelection && SelectedTag(StartupSceneBox) is { Length: > 0 } chosen
            ? chosen
            : _settings.StartupSceneId;

        StartupSceneBox.Items.Clear();
        StartupSceneBox.Items.Add(new WpfComboBoxItem { Tag = "", Content = "Don't recall a scene" });
        foreach (var scene in _settings.Scenes)
            StartupSceneBox.Items.Add(new WpfComboBoxItem { Tag = scene.Id, Content = scene.DisplayName });

        SelectByTag(StartupSceneBox, wanted);
    }

    private void Scenes_Click(object sender, RoutedEventArgs e)
    {
        // The scene editor saves straight through and captures the live rig, so apply this dialog's
        // pending edits first — otherwise its Save would persist stale values from around it.
        if (!Apply())
            return;

        var dialog = new SceneWindow(_settings, _engine) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            PopulateStartupScenes(keepSelection: true);
            // Scene names and ids are what the signal rows offer. A deleted scene leaves the row
            // pointing at nothing, which the dropdown has to show.
            RefreshMidiSceneChoices();
        }
    }

    private void ShowSettingsFilePath()
    {
        string path = AppSettings.CurrentFilePath;
        SettingsPathText.Inlines.Clear();
        SettingsPathText.Inlines.Add("Currently using ");
        var link = new Hyperlink(new Run(path))
        {
            Foreground = System.Windows.SystemColors.HotTrackBrush,
            ToolTip = "Open the folder containing this file",
        };
        link.Click += (_, _) => OpenSettingsFolder(path);
        SettingsPathText.Inlines.Add(link);
    }

    /// <summary>Opens Explorer on the folder that holds the settings file, with the file selected when it exists.</summary>
    private static void OpenSettingsFolder(string path)
    {
        try
        {
            string? folder = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(folder))
                return;

            Directory.CreateDirectory(folder);
            string argument = File.Exists(path)
                ? $"/select,\"{path}\""
                : $"\"{folder}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", argument) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorLog.Write("settings folder", ex);
        }
    }

    private void SaveToFile_Click(object sender, RoutedEventArgs e) =>
        TryExportSettings("Save Slide Colours settings");

    /// <summary>
    /// Writes the settings currently on screen to a file the user picks. Returns false when the
    /// fields don't validate, the dialog is cancelled, or the write fails — nothing was exported.
    /// </summary>
    private bool TryExportSettings(string dialogTitle)
    {
        // Write what's on screen, not what was last saved.
        if (!Apply())
            return false;

        var dialog = new SaveFileDialog
        {
            Title = dialogTitle,
            FileName = $"SlideColours-settings-{DateTime.Now:yyyy-MM-dd}.json",
            DefaultExt = ".json",
            Filter = "Slide Colours settings (*.json)|*.json|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true)
            return false;

        try
        {
            _settings.SaveTo(dialog.FileName);
            return true;
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(this, $"Couldn't save that file:\n\n{ex.Message}", "Slide Colours",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        // One statement, and buttons that name the action. Yes/No cannot answer both "reset?"
        // and "save a copy first?" at the same time.
        switch (AskReset())
        {
            case ResetChoice.Cancel:
                return;
            case ResetChoice.SaveThenReset:
                // Cancelling that save, or a failed write, leaves the current settings alone.
                if (!TryExportSettings("Save current settings before resetting"))
                    return;
                break;
        }

        // RigInitialised stops MigrateRig from putting the starter light back. A reset clears the rig.
        var defaults = new AppSettings { RigInitialised = true };
        defaults.MigrateRig();
        ReplaceSettings(defaults);
    }

    private enum ResetChoice { Cancel, SaveThenReset, ResetOnly }

    private ResetChoice AskReset()
    {
        var choice = ResetChoice.Cancel;
        var window = new Window
        {
            Title = "Slide Colours",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            Background = System.Windows.Media.Brushes.White,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
            FontSize = 12,
        };

        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Reset all settings. Lights, groups and scenes are removed, and every other setting goes back to its default.",
            TextWrapping = TextWrapping.Wrap,
            Width = 420,
            Margin = new Thickness(20, 18, 20, 4),
        });

        var save = new Button
        {
            Content = "Save a copy, then reset",
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true,
        };
        var reset = new Button
        {
            Content = "Reset without saving",
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0),
        };
        var cancel = new Button
        {
            Content = "Cancel",
            Padding = new Thickness(12, 5, 12, 5),
            MinWidth = 80,
            IsCancel = true,
        };
        save.Click += (_, _) => { choice = ResetChoice.SaveThenReset; window.DialogResult = true; };
        reset.Click += (_, _) => { choice = ResetChoice.ResetOnly; window.DialogResult = true; };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(20, 14, 20, 16),
        };
        buttons.Children.Add(save);
        buttons.Children.Add(reset);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        window.Content = panel;

        window.ShowDialog();
        return choice;
    }

    private void LoadFromFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load Slide Colours settings",
            DefaultExt = ".json",
            Filter = "Slide Colours settings (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
            return;

        AppSettings loaded;
        try
        {
            loaded = AppSettings.LoadFrom(dialog.FileName);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(this, $"Couldn't read that file:\n\n{ex.Message}", "Slide Colours",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = WpfMessageBox.Show(this,
            $"Replace all current settings with {Path.GetFileName(dialog.FileName)}?\n\n" +
            $"This file has {loaded.Fixtures.Count} light(s) in {loaded.Groups.Count} group(s). " +
            "Your current lights, groups and settings will be overwritten.",
            "Slide Colours", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK)
            return;

        ReplaceSettings(loaded);
    }

    /// <summary>
    /// Overwrites the live settings with <paramref name="incoming"/> and brings every service that
    /// reads them back into line. The pill's on-screen position is kept: it belongs to this screen,
    /// and a file from another machine could otherwise drop it off the edge.
    /// </summary>
    private void ReplaceSettings(AppSettings incoming)
    {
        double left = _settings.WindowLeft, top = _settings.WindowTop;
        _settings.CopyFrom(incoming);
        _settings.WindowLeft = left;
        _settings.WindowTop = top;

        _settings.Save();

        // The form is filled from the new settings before anything else, so a failure while the
        // services restart cannot leave the window showing the values that were just replaced.
        LoadFromSettings();
        if (CategoryList.SelectedItem is ListBoxItem selected && selected.Tag is string key)
            ShowCategory(key);

        try
        {
            // A patch test still holds the fixtures that just went away.
            _engine.StopPatchTest();
            TestStatusText.Text = "";
            _engine.ReloadRig();
            _slides.ProPresenter.Reconnect();
            _slides.Proclaim.Reconnect();
            _screen.Restart();
            _audio.Restart();

            // The new settings carry their own remote and MIDI setup, so both have to be brought
            // into line here. Apply() can't do it afterwards: the fields now match what was just
            // loaded, so it sees nothing changed and leaves them as they were. MIDI off only stops
            // listening; a Slide Colours loopback that already exists is left in place.
            _remote.Restart();
            _midi.Restart();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("replace settings", ex);
        }

        ShowMidiStatus();
        if (_remote.Status is { } remoteProblem)
            WpfMessageBox.Show(this, remoteProblem, "Slide Colours", MessageBoxButton.OK, MessageBoxImage.Warning);
        if (_midi.Status is { } midiProblem)
            WpfMessageBox.Show(this, midiProblem, "Slide Colours", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Rig_Click(object sender, RoutedEventArgs e)
    {
        // The rig editor saves straight through, so the rest of this dialog's fields are applied
        // first — otherwise its Save would persist settings that still hold the old values.
        if (!Apply())
            return;

        var dialog = new RigWindow(_settings, _engine) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            RefreshRigSummary();
            // Groups may have been renamed, added or deleted underneath this dialog, and deleting
            // one prunes it out of every scene.
            PopulateStartupGroups(keepSelection: true);
            PopulateStartupScenes(keepSelection: true);
        }
    }

    private void RefreshRigSummary()
    {
        int lights = _settings.Fixtures.Count;
        int groups = _settings.Groups.Count;
        int scenes = _settings.Scenes.Count;
        RigSummaryText.Text = $"{lights} {(lights == 1 ? "light" : "lights")}, "
                            + $"{groups} {(groups == 1 ? "group" : "groups")}, "
                            + $"{scenes} {(scenes == 1 ? "scene" : "scenes")}";
    }

    private void ShowUpdateState(UpdateInfo? info)
    {
        if (info != null)
        {
            UpdateStatusText.Text = $"Version {info.Version.ToString(3)} is available.";
            UpdateStatusText.Visibility = Visibility.Visible;
            InstallUpdateButton.Visibility = Visibility.Visible;

            bool hasNotes = Uri.TryCreate(info.ReleaseUrl, UriKind.Absolute, out var uri);
            if (hasNotes)
                ReleaseNotesLink.NavigateUri = uri;
            ReleaseNotesText.Visibility = hasNotes ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            ReleaseNotesText.Visibility = Visibility.Collapsed;
        }
    }

    private void Hyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            // Works for http(s) links (browser) and mailto: links (mail client).
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // No default browser / mail client, or launch blocked — nothing useful to do.
        }
        e.Handled = true;
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = "Checking…";
        UpdateStatusText.Visibility = Visibility.Visible;
        try
        {
            var info = await _update.CheckAsync();
            if (info != null)
                ShowUpdateState(info);
            else
                UpdateStatusText.Text = "You're on the latest version.";
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        var info = _update.Available;
        if (info == null)
            return;

        var confirm = WpfMessageBox.Show(this,
            $"Download and install version {info.Version.ToString(3)}?\n\n" +
            "Slide Colours will close and reopen. A copy of the current version is kept next to the app.",
            "Slide Colours", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK)
            return;

        InstallUpdateButton.IsEnabled = false;
        CheckUpdateButton.IsEnabled = false;
        var progress = new Progress<double>(p => UpdateStatusText.Text = $"Downloading… {p:P0}");
        try
        {
            await _update.DownloadAndApplyAsync(info, progress);
            // The new exe has launched; close this instance so it can take over.
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Update failed: {ex.Message}";
            InstallUpdateButton.IsEnabled = true;
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Apply())
            DialogResult = true;
    }

    private void LoadMidi()
    {
        _suspendMidi = true;
        PopulateMidiPorts();

        MidiOffRadio.IsChecked = _settings.MidiMode == MidiModes.Off;
        MidiPortRadio.IsChecked = _settings.MidiMode == MidiModes.Port;
        MidiVirtualRadio.IsChecked = _settings.MidiMode == MidiModes.Virtual;
        if (MidiOffRadio.IsChecked != true && MidiPortRadio.IsChecked != true && MidiVirtualRadio.IsChecked != true)
            MidiOffRadio.IsChecked = true;
        MidiPortBox.IsEnabled = MidiPortRadio.IsChecked == true;

        MidiMapPanel.Children.Clear();
        foreach (var map in _settings.MidiMappings)
            MidiMapPanel.Children.Add(BuildMidiRow(map));
        MidiMapEmpty.Visibility = MidiMapPanel.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        MidiLastText.Text = "";
        MidiLastText.Visibility = Visibility.Collapsed;
        ShowMidiStatus();
        _suspendMidi = false;
    }

    private void PopulateMidiPorts()
    {
        MidiPortBox.Items.Clear();
        MidiPortBox.Items.Add(new WpfComboBoxItem { Tag = "", Content = "(choose a port)" });
        foreach (string name in MidiControl.ListInputs())
            MidiPortBox.Items.Add(new WpfComboBoxItem { Tag = name, Content = name });

        string saved = _settings.MidiPortName ?? "";
        if (saved.Length > 0 && !MidiPortBox.Items.Cast<WpfComboBoxItem>().Any(i => (string)i.Tag == saved))
            MidiPortBox.Items.Add(new WpfComboBoxItem { Tag = saved, Content = $"{saved} (not connected)" });

        SelectByTag(MidiPortBox, saved);
    }

    private void MidiSource_Changed(object sender, RoutedEventArgs e)
    {
        if (_suspendMidi || MidiPortBox == null)
            return;
        MidiPortBox.IsEnabled = MidiPortRadio.IsChecked == true;
    }

    private void MidiAdd_Click(object sender, RoutedEventArgs e)
    {
        var map = new MidiMapping();
        if (_settings.Scenes.Count == 1)
            map.SceneId = _settings.Scenes[0].Id;
        MidiMapPanel.Children.Add(BuildMidiRow(map));
        MidiMapEmpty.Visibility = Visibility.Collapsed;
    }

    private void ShowMidiStatus()
    {
        if (_midi.Status is { } problem)
        {
            MidiStatusText.Text = problem;
            MidiStatusText.Foreground = System.Windows.Media.Brushes.OrangeRed;
            return;
        }

        MidiStatusText.Text = _midi.Description;
        MidiStatusText.Foreground = System.Windows.Media.Brushes.Gray;
    }

    private void OnMidiStateChanged() => Dispatcher.BeginInvoke(ShowMidiStatus);

    private void OnMidiMessage(MidiMessage message) => Dispatcher.BeginInvoke(() =>
    {
        MidiLastText.Text = "Last signal: " + message.Describe();
        MidiLastText.Visibility = Visibility.Visible;
    });

    /// <summary>Refills the scene dropdowns after the scene editor closes, keeping each row's pick.</summary>
    private void RefreshMidiSceneChoices()
    {
        foreach (Border border in MidiMapPanel.Children)
        {
            if (border.Tag is not MidiRow row)
                continue;
            FillSceneBox(row.Scene, SelectedTag(row.Scene));
        }
    }

    private bool TryReadMidi(out string mode, out string port, out List<MidiMapping> maps, out string? error)
    {
        mode = MidiVirtualRadio.IsChecked == true ? MidiModes.Virtual
            : MidiPortRadio.IsChecked == true ? MidiModes.Port
            : MidiModes.Off;
        port = SelectedTag(MidiPortBox);
        maps = new List<MidiMapping>();
        error = null;

        if (mode == MidiModes.Port && port.Length == 0)
        {
            error = "Choose a MIDI port to listen on.";
            return false;
        }

        foreach (Border border in MidiMapPanel.Children)
        {
            if (border.Tag is not MidiRow row)
                continue;

            if (!int.TryParse(row.Number.Text.Trim(), out int number) || number < 0 || number > 127)
            {
                error = "Signal numbers run from 0 to 127. That's the note, controller or program number Proclaim sends.";
                return false;
            }

            string action = SelectedTag(row.Action);
            string sceneId = SelectedTag(row.Scene);
            if (action == MidiActions.Scene && sceneId.Length == 0)
            {
                error = "Choose a scene for each signal, or pick Output on, Output off or Output toggle instead.";
                return false;
            }

            maps.Add(new MidiMapping
            {
                Kind = SelectedTag(row.Kind),
                Channel = int.TryParse(SelectedTag(row.Channel), out int channel) ? channel : 0,
                Number = number,
                Action = action,
                SceneId = action == MidiActions.Scene ? sceneId : "",
            });
        }

        return true;
    }

    private static bool MidiMapsEqual(List<MidiMapping> current, List<MidiMapping> edited)
    {
        if (current.Count != edited.Count)
            return false;
        for (int i = 0; i < current.Count; i++)
        {
            MidiMapping a = current[i], b = edited[i];
            if (a.Kind != b.Kind || a.Channel != b.Channel || a.Number != b.Number
                || a.Action != b.Action || a.SceneId != b.SceneId)
                return false;
        }
        return true;
    }

    private Border BuildMidiRow(MidiMapping map)
    {
        var row = new MidiRow();
        var kind = new WpfComboBox { Margin = new Thickness(0, 2, 4, 2), MinWidth = 110 };
        foreach (string value in new[] { MidiKinds.NoteOn, MidiKinds.NoteOff, MidiKinds.ControlChange, MidiKinds.Program })
            kind.Items.Add(new WpfComboBoxItem { Tag = value, Content = MidiKinds.Label(value) });
        SelectByTag(kind, MidiKinds.Normalise(map.Kind));

        var channel = new WpfComboBox { Margin = new Thickness(0, 2, 4, 2), MinWidth = 70 };
        channel.Items.Add(new WpfComboBoxItem { Tag = "0", Content = "Any channel" });
        for (int n = 1; n <= 16; n++)
            channel.Items.Add(new WpfComboBoxItem { Tag = n.ToString(), Content = $"Ch {n}" });
        SelectByTag(channel, Math.Clamp(map.Channel, 0, 16).ToString());

        string kindValue = MidiKinds.Normalise(map.Kind);
        var numberLabel = new TextBlock
        {
            Text = NumberCaption(kindValue),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 6, 0),
        };
        var number = new TextBox
        {
            Text = map.Number.ToString(),
            Width = 52,
            Margin = new Thickness(0, 2, 0, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = NumberToolTip(kindValue),
        };
        kind.SelectionChanged += (_, _) =>
        {
            string selected = SelectedTag(kind);
            numberLabel.Text = NumberCaption(selected);
            number.ToolTip = NumberToolTip(selected);
        };

        var numberLine = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        numberLine.Children.Add(numberLabel);
        numberLine.Children.Add(number);

        var action = new WpfComboBox { Margin = new Thickness(0, 2, 4, 2), MinWidth = 110 };
        foreach (string value in new[] { MidiActions.Scene, MidiActions.OutputOn, MidiActions.OutputOff, MidiActions.OutputToggle })
            action.Items.Add(new WpfComboBoxItem { Tag = value, Content = MidiActions.Label(value) });
        SelectByTag(action, MidiActions.Normalise(map.Action));

        var scene = new WpfComboBox { Margin = new Thickness(0, 2, 4, 2), MinWidth = 90 };
        FillSceneBox(scene, map.SceneId);
        scene.Visibility = MidiActions.Normalise(map.Action) == MidiActions.Scene ? Visibility.Visible : Visibility.Collapsed;
        action.SelectionChanged += (_, _) =>
            scene.Visibility = SelectedTag(action) == MidiActions.Scene ? Visibility.Visible : Visibility.Collapsed;

        var remove = new Button { Content = "Remove", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 2, 0, 2) };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        Grid.SetRow(kind, 0); Grid.SetColumn(kind, 0);
        Grid.SetRow(channel, 0); Grid.SetColumn(channel, 1);
        Grid.SetRow(numberLine, 0); Grid.SetColumn(numberLine, 2);
        Grid.SetRow(action, 1); Grid.SetColumn(action, 0);
        Grid.SetRow(scene, 1); Grid.SetColumn(scene, 1);
        Grid.SetColumnSpan(scene, 1);
        Grid.SetRow(remove, 1); Grid.SetColumn(remove, 2);
        remove.HorizontalAlignment = HorizontalAlignment.Left;

        grid.Children.Add(kind);
        grid.Children.Add(channel);
        grid.Children.Add(numberLine);
        grid.Children.Add(action);
        grid.Children.Add(scene);
        grid.Children.Add(remove);

        // A line under each signal, so the two rows that belong together stay one group.
        var border = new Border
        {
            Child = grid,
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE1, 0xE1, 0xE1)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 6, 0, 8),
            Margin = new Thickness(0, 0, 0, 4),
        };
        row.Kind = kind;
        row.Channel = channel;
        row.Number = number;
        row.Action = action;
        row.Scene = scene;
        border.Tag = row;
        remove.Click += (_, _) =>
        {
            MidiMapPanel.Children.Remove(border);
            MidiMapEmpty.Visibility = MidiMapPanel.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        return border;
    }

    /// <summary>The label in front of the number. It follows the signal type selected beside it.</summary>
    private static string NumberCaption(string kind) => kind switch
    {
        MidiKinds.ControlChange => "Controller:",
        MidiKinds.Program => "Program:",
        _ => "Note:",
    };

    private static string NumberToolTip(string kind) => kind switch
    {
        MidiKinds.ControlChange => "The controller number, 0–127. The value sent with it is ignored.",
        MidiKinds.Program => "The program number, 0–127.",
        _ => "The note number, 0–127. A note-on of velocity 0 counts as note-off.",
    };

    private void FillSceneBox(WpfComboBox box, string selectedId)
    {
        box.Items.Clear();
        box.Items.Add(new WpfComboBoxItem { Tag = "", Content = "(choose a scene)" });
        foreach (var scene in _settings.Scenes)
            box.Items.Add(new WpfComboBoxItem { Tag = scene.Id, Content = scene.DisplayName });
        if (selectedId.Length > 0 && !box.Items.Cast<WpfComboBoxItem>().Any(i => (string)i.Tag == selectedId))
            box.Items.Add(new WpfComboBoxItem { Tag = selectedId, Content = "(missing scene)" });
        SelectByTag(box, selectedId);
    }

    private sealed class MidiRow
    {
        public WpfComboBox Kind = null!;
        public WpfComboBox Channel = null!;
        public TextBox Number = null!;
        public WpfComboBox Action = null!;
        public WpfComboBox Scene = null!;
    }
}
