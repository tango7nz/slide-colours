using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using SlideColours.Models;
using SlideColours.Services;
using SlideColours.Ui;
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

    /// <summary>Settings as they were when this dialog opened, so Cancel can put them back.</summary>
    private AppSettings _opened = null!;

    /// <summary>True after Lights &amp; groups Save. Cancel keeps that rig and restores everything else.</summary>
    private bool _rigSaved;

    /// <summary>True after Scenes Save. Cancel keeps those scenes and restores everything else.</summary>
    private bool _scenesSaved;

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
        _opened = _settings.Clone();
        Closing += OnClosing;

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

        ComboBoxes.SelectByTag(ProtocolBox, _settings.Protocol);
        TargetIpBox.Text = _settings.TargetIp;
        UniverseBox.Text = _settings.Universe.ToString();
        RefreshRigSummary();

        ComPortBox.Items.Clear();
        foreach (var name in SerialPort.GetPortNames().Distinct().OrderBy(n => n))
            ComPortBox.Items.Add(name);
        ComPortBox.Text = _settings.ComPort;

        PopulateDisplays();
        SmoothingBox.Text = _settings.CaptureSmoothingMs.ToString();
        ComboBoxes.SelectByTag(CaptureFpsBox, _settings.CaptureFps.ToString(), "30");

        PopulateAudioDevices();
        AudioBandSlider.Value = Math.Clamp(_settings.AudioBandHighHz / 10 * 10, 80, 200);
        AudioGateSlider.Value = Math.Clamp(_settings.AudioGateDb, -80, -20);
        ComboBoxes.SelectByTag(AudioResponseBox, _settings.AudioResponseMs.ToString(), "400");

        FadeBox.Text = _settings.FadeMs.ToString();
        BrightnessSlider.Value = _settings.BrightnessPercent;
        SaturationSlider.Value = _settings.SaturationBoostPercent;
        FullBrightnessCheck.IsChecked = _settings.FullBrightnessColours;
        ComboBoxes.SelectByTag(FallbackBox, _settings.Fallback);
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

        ComboBoxes.SelectByTag(CaptureDisplayBox, saved);
    }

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
        string wanted = keepSelection && ComboBoxes.SelectedTag(StartupGroupBox) is { Length: > 0 } chosen
            ? chosen
            : _settings.StartupGroupId;

        StartupGroupBox.Items.Clear();
        StartupGroupBox.Items.Add(new WpfComboBoxItem { Tag = "", Content = "Last used" });
        foreach (var group in _settings.Groups)
            StartupGroupBox.Items.Add(new WpfComboBoxItem { Tag = group.Id, Content = group.DisplayName });

        ComboBoxes.SelectByTag(StartupGroupBox, wanted);
    }

    private void ProtocolBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loaded)
            UpdateProtocolFields();
    }

    private void UpdateProtocolFields()
    {
        string protocol = ComboBoxes.SelectedTag(ProtocolBox);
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

    private bool Apply() => Apply(persist: true);

    /// <summary>
    /// Copies the form into the live settings. <paramref name="persist"/> writes the file; Lights
    /// and Scenes pass false so opening those editors does not commit the rest of this dialog.
    /// </summary>
    private bool Apply(bool persist)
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

        string protocol = ComboBoxes.SelectedTag(ProtocolBox);

        if (!int.TryParse(UniverseBox.Text.Trim(), out int universe))
            universe = _settings.Universe;
        if (protocol is "artnet" or "sacn")
        {
            int min = protocol == "sacn" ? 1 : 0;
            int max = protocol == "sacn" ? 63999 : 32767;
            if (universe < min || universe > max)
            {
                SelectCategory("Output");
                WpfMessageBox.Show(this,
                    protocol == "sacn"
                        ? "sACN universes run from 1 to 63999."
                        : "Art-Net universes run from 0 to 32767.",
                    "Slide Colours");
                return false;
            }
        }

        if (!int.TryParse(FadeBox.Text.Trim(), out int fadeMs) || fadeMs < 0)
            fadeMs = _settings.FadeMs;

        if (!int.TryParse(SmoothingBox.Text.Trim(), out int smoothingMs) || smoothingMs < 0)
            smoothingMs = _settings.CaptureSmoothingMs;
        if (!int.TryParse(ComboBoxes.SelectedTag(CaptureFpsBox), out int captureFps))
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
        bool displayChanged = _settings.CaptureDisplay != ComboBoxes.SelectedTag(CaptureDisplayBox);

        if (!int.TryParse(ComboBoxes.SelectedTag(AudioResponseBox), out int audioResponseMs))
            audioResponseMs = _settings.AudioResponseMs;

        _settings.ProPresenterHost = HostBox.Text.Trim();
        _settings.ProPresenterPort = port;
        _settings.ProclaimHost = ProclaimHostBox.Text.Trim();
        _settings.ProclaimPort = proclaimPort;
        _settings.Protocol = protocol;
        _settings.TargetIp = TargetIpBox.Text.Trim();
        _settings.Universe = universe;
        _settings.ComPort = ComPortBox.Text.Trim();
        _settings.CaptureDisplay = ComboBoxes.SelectedTag(CaptureDisplayBox);
        _settings.CaptureSmoothingMs = smoothingMs;
        _settings.CaptureFps = captureFps;
        // Device, band and gate are already live — see AudioDevice_Changed — so only the settle
        // time is new here, and it's read fresh on every buffer.
        _settings.AudioDeviceId = ComboBoxes.SelectedTag(AudioDeviceBox);
        _settings.AudioBandHighHz = (int)AudioBandSlider.Value;
        _settings.AudioGateDb = (int)AudioGateSlider.Value;
        _settings.AudioResponseMs = audioResponseMs;
        _settings.FadeMs = fadeMs;
        _settings.BrightnessPercent = (int)BrightnessSlider.Value;
        _settings.SaturationBoostPercent = (int)SaturationSlider.Value;
        _settings.FullBrightnessColours = FullBrightnessCheck.IsChecked == true;
        _settings.Fallback = ComboBoxes.SelectedTag(FallbackBox);
        _settings.RemoteEnabled = RemoteEnabledCheck.IsChecked == true;
        _settings.RemotePort = remotePort;
        _settings.RemoteKey = RemoteKeyBox.Text.Trim();
        _settings.MidiMode = midiMode;
        _settings.MidiPortName = midiPort;
        _settings.MidiMappings = midiMaps;
        _settings.StartEnabled = StartEnabledCheck.IsChecked == true;
        _settings.StartupGroupId = ComboBoxes.SelectedTag(StartupGroupBox);
        _settings.StartupSceneId = ComboBoxes.SelectedTag(StartupSceneBox);
        _settings.AutoCheckForUpdates = AutoCheckUpdatesCheck.IsChecked == true;

        if (persist && !_settings.Save())
        {
            WpfMessageBox.Show(this,
                "Couldn't save settings. The lights will keep using these values until the app closes, but they may not be here next time.",
                "Slide Colours", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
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
        _opened = _settings.Clone();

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
        string wanted = keepSelection && ComboBoxes.SelectedTag(StartupSceneBox) is { Length: > 0 } chosen
            ? chosen
            : _settings.StartupSceneId;

        StartupSceneBox.Items.Clear();
        StartupSceneBox.Items.Add(new WpfComboBoxItem { Tag = "", Content = "Don't recall a scene" });
        foreach (var scene in _settings.Scenes)
            StartupSceneBox.Items.Add(new WpfComboBoxItem { Tag = scene.Id, Content = scene.DisplayName });

        ComboBoxes.SelectByTag(StartupSceneBox, wanted);
    }

    private void Scenes_Click(object sender, RoutedEventArgs e)
    {
        // The scene editor reads the live settings, so copy this dialog's fields across first.
        // Do not write the file: Cancel on Settings must still be able to undo those fields.
        if (!Apply(persist: false))
            return;

        var dialog = new SceneWindow(_settings, _engine) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _scenesSaved = true;
            PopulateStartupScenes(keepSelection: true);
            // Scene names and ids are what the signal rows offer. A deleted scene leaves the row
            // pointing at nothing, which the dropdown has to show.
            RefreshMidiSceneChoices();
        }
    }

    private void Rig_Click(object sender, RoutedEventArgs e)
    {
        // The rig editor reads the live settings, so copy this dialog's fields across first.
        // Do not write the file: Cancel on Settings must still be able to undo those fields.
        if (!Apply(persist: false))
            return;

        var dialog = new RigWindow(_settings, _engine) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _rigSaved = true;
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

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (DialogResult == true)
            return;
        RestoreAfterCancel();
    }

    /// <summary>
    /// Puts back the settings from when the dialog opened. A rig or scene list that was saved in
    /// its own editor is kept: those windows have their own Save, and throwing that away because
    /// Settings was cancelled would lose work the operator already confirmed.
    /// </summary>
    private void RestoreAfterCancel()
    {
        var fixtures = _settings.Fixtures;
        var groups = _settings.Groups;
        var scenes = _settings.Scenes;
        bool keepRig = _rigSaved;
        bool keepScenes = _scenesSaved;

        _settings.CopyFrom(_opened);
        if (keepRig)
        {
            _settings.Fixtures = fixtures;
            _settings.Groups = groups;
        }
        if (keepScenes)
            _settings.Scenes = scenes;
        _settings.MigrateRig();
        _settings.Save();

        try
        {
            _engine.StopPatchTest();
            _engine.ReloadRig();
            _slides.ProPresenter.Reconnect();
            _slides.Proclaim.Reconnect();
            _screen.Restart();
            _audio.Restart();
            _remote.Restart();
            _midi.Restart();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("settings cancel", ex);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Apply())
            DialogResult = true;
    }
}
