using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SlideColours.Models;
using SlideColours.Services;
using SlideColours.Ui;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfComboBoxItem = System.Windows.Controls.ComboBoxItem;

namespace SlideColours;

/// <summary>
/// Editor for the rig: the individual lights and the groups built from them. Edits are made on
/// copies so Cancel really cancels; Save writes them back and reloads the engine. Find addresses
/// walks unknown channels on the live output and adds a light for each one you keep.
/// </summary>
public partial class RigWindow : Window
{
    private readonly AppSettings _settings;
    private readonly LightingEngine _engine;
    private readonly List<Fixture> _fixtures;
    private readonly List<LightGroup> _groups;

    /// <summary>Set while controls are being populated, so the change handlers don't write back.</summary>
    private bool _suspend;

    /// <summary>True while Find addresses has replaced the light detail fields.</summary>
    private bool _scanning;

    /// <summary>Start channel currently lit, or 0 when the search has nothing left to try.</summary>
    private int _scanChannel;

    /// <summary>Last start channel actually shown, so raising Through channel continues forward.</summary>
    private int _scanReached;

    /// <summary>Last start channel the search will try. Candidates step up from 1.</summary>
    private int _scanThrough = 64;

    /// <summary>Token of the probe currently on stage. -1 when nothing is being probed.</summary>
    private int _probeToken = -1;

    /// <summary>Most recent light added by This one during this pass, so Stop can select it.</summary>
    private Fixture? _lastFound;

    public RigWindow(AppSettings settings, LightingEngine engine)
    {
        _settings = settings;
        _engine = engine;
        _fixtures = settings.Fixtures.Select(f => f.Clone()).ToList();
        _groups = settings.Groups.Select(g => g.Clone()).ToList();

        InitializeComponent();

        RebuildFixtureList(0);
        RebuildGroupList(IndexOfActiveGroup());
        RefreshWarnings();

        _engine.AddressProbeColourChanged += OnAddressProbeColour;

        // Don't leave a light flashing on stage after this window has gone.
        Closed += (_, _) =>
        {
            _engine.AddressProbeColourChanged -= OnAddressProbeColour;
            _engine.StopPatchTest();
        };
    }

    private int IndexOfActiveGroup()
    {
        int index = _groups.FindIndex(g => g.Id == _settings.ActiveGroupId);
        return index < 0 ? 0 : index;
    }

    // ---------------------------------------------------------------- lights

    private Fixture? SelectedFixture => (FixtureList.SelectedItem as ListBoxItem)?.Tag as Fixture;

    private void RebuildFixtureList(int select)
    {
        _suspend = true;
        FixtureList.Items.Clear();
        foreach (var fixture in _fixtures)
            FixtureList.Items.Add(new ListBoxItem { Content = fixture.Describe(), Tag = fixture });
        _suspend = false;

        FixtureList.SelectedIndex = _fixtures.Count == 0 ? -1 : Math.Clamp(select, 0, _fixtures.Count - 1);
        LoadFixtureDetail();
    }

    private void LoadFixtureDetail()
    {
        _suspend = true;
        var fixture = SelectedFixture;

        bool editing = !_scanning;
        FixtureDetail.IsEnabled = editing && fixture != null;
        RemoveFixtureButton.IsEnabled = editing && fixture != null;
        FlashFixtureButton.IsEnabled = editing && fixture != null;
        AddFixtureButton.IsEnabled = editing;
        FindAddressesButton.IsEnabled = editing;
        FixtureNameBox.Text = fixture?.Name ?? "";
        FixtureChannelBox.Text = fixture?.StartChannel.ToString() ?? "";
        ComboBoxes.SelectByTag(FixtureLayoutBox, fixture?.ResolvedLayout ?? FixtureLayouts.Rgb);

        _suspend = false;
    }

    private void FixtureList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suspend)
            LoadFixtureDetail();
    }

    private void FixtureField_Changed(object sender, RoutedEventArgs e)
    {
        if (_suspend || SelectedFixture is not { } fixture)
            return;

        fixture.Name = FixtureNameBox.Text;
        // Only accept a parsable channel — mid-typing the box is briefly empty or out of range,
        // and overwriting the text there would fight the user.
        if (int.TryParse(FixtureChannelBox.Text.Trim(), out int channel) && channel is >= 1 and <= 512)
            fixture.StartChannel = channel;
        fixture.Layout = ComboBoxes.SelectedTag(FixtureLayoutBox, FixtureLayouts.Rgb);
        fixture.Normalise();

        // Relabel in place rather than rebuilding the list, which would steal focus from the caret.
        if (FixtureList.SelectedItem is ListBoxItem item)
            item.Content = fixture.Describe();
        RelabelMembership();
        RefreshWarnings();
    }

    private void AddFixture_Click(object sender, RoutedEventArgs e)
    {
        string layout = SelectedFixture?.ResolvedLayout
            ?? (_fixtures.Count > 0 ? _fixtures[^1].ResolvedLayout : FixtureLayouts.Rgb);
        var added = new Fixture
        {
            Name = $"Light {_fixtures.Count + 1}",
            StartChannel = NextFreeChannel(),
            Layout = layout,
        };
        added.Normalise();
        _fixtures.Add(added);
        RebuildFixtureList(_fixtures.Count - 1);
        RebuildMembership();
        RefreshWarnings();

        FixtureNameBox.Focus();
        FixtureNameBox.SelectAll();
    }

    /// <summary>First channel past everything already patched, so added lights don't overlap by default.</summary>
    private int NextFreeChannel()
    {
        int next = _fixtures.Count == 0
            ? 1
            : _fixtures.Max(f => f.StartChannel + f.ChannelCount);
        return Math.Clamp(next, 1, 512);
    }

    /// <summary>
    /// Identifies one light on stage. The engine is handed this window's working copy, not the
    /// saved fixture, so you can type a channel and check it before committing — which is the
    /// moment you actually want to know whether you got it right.
    /// </summary>
    private void FlashFixture_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFixture is { } fixture)
            _engine.RunPatchTest(new[] { fixture });
    }

    // --------------------------------------------------------- find addresses

    private string ScanLayout =>
        ScanRgbaRadio.IsChecked == true ? FixtureLayouts.RgbaDimmer8
        : ScanDimmerRadio.IsChecked == true ? FixtureLayouts.DimmerRgb
        : FixtureLayouts.Rgb;

    private int ScanWidth => FixtureLayouts.ChannelCount(ScanLayout);

    private void FindAddresses_Click(object sender, RoutedEventArgs e)
    {
        if (_scanning)
            return;

        _scanning = true;
        _lastFound = null;
        _scanChannel = 0;
        _scanReached = 0;
        _probeToken = -1;

        _suspend = true;
        string layout = SelectedFixture?.ResolvedLayout ?? FixtureLayouts.DimmerRgb;
        ScanRgbRadio.IsChecked = layout == FixtureLayouts.Rgb;
        ScanDimmerRadio.IsChecked = layout == FixtureLayouts.DimmerRgb;
        ScanRgbaRadio.IsChecked = layout == FixtureLayouts.RgbaDimmer8;
        _suspend = false;

        FixtureDetail.Visibility = Visibility.Collapsed;
        ScanPanel.Visibility = Visibility.Visible;
        SaveButton.IsDefault = false;
        ScanAcceptButton.IsDefault = true;
        // Esc stops the search. Leaving Cancel as IsCancel would close the window anyway,
        // because that key is handled even after PreviewKeyDown marks it handled.
        CancelButton.IsCancel = false;
        LoadFixtureDetail();

        ShowCandidate(NextFree(0));
    }

    private void ScanAccept_Click(object sender, RoutedEventArgs e)
    {
        if (!_scanning || _scanChannel < 1)
            return;

        int kept = _scanChannel;
        var fixture = new Fixture
        {
            Name = $"Light {_fixtures.Count + 1}",
            StartChannel = kept,
            Layout = ScanLayout,
        };
        fixture.Normalise();
        _fixtures.Add(fixture);
        _lastFound = fixture;

        RebuildFixtureList(_fixtures.Count - 1);
        RebuildMembership();
        RefreshWarnings();
        ShowCandidate(NextFree(kept));
    }

    private void ScanSkip_Click(object sender, RoutedEventArgs e)
    {
        if (!_scanning || _scanChannel < 1)
            return;

        ShowCandidate(NextFree(_scanChannel));
    }

    private void ScanBack_Click(object sender, RoutedEventArgs e)
    {
        if (!_scanning)
            return;

        int before = _scanChannel >= 1 ? _scanChannel : _scanThrough + 1;
        int? previous = PreviousFree(before);
        if (previous != null)
            ShowCandidate(previous);
    }

    private void ScanStop_Click(object sender, RoutedEventArgs e) => StopScan();

    private void ScanLayout_Changed(object sender, RoutedEventArgs e)
    {
        if (_suspend || !_scanning)
            return;

        Reanchor(restartSame: true);
    }

    private void ScanThrough_GotFocus(object sender, RoutedEventArgs e)
    {
        // Enter in this box commits the number. It must not also keep the address on stage.
        if (_scanning)
            ScanAcceptButton.IsDefault = false;
    }

    private void ScanThrough_LostFocus(object sender, RoutedEventArgs e) =>
        ApplyThroughChannel(restoreDefault: true);

    /// <summary>
    /// Applies Through channel when the box is left, not on each keystroke. "6" on the way to
    /// "64" would otherwise yank the search back to the start of the universe. Enter while the
    /// box is focused commits the number and leaves the default button off, so that key doesn't
    /// also keep the address.
    /// </summary>
    private void ApplyThroughChannel(bool restoreDefault)
    {
        if (int.TryParse(ScanThroughBox.Text.Trim(), out int through) && through is >= 1 and <= 512)
            _scanThrough = through;

        _suspend = true;
        ScanThroughBox.Text = _scanThrough.ToString();
        _suspend = false;

        if (!_scanning)
            return;

        if (restoreDefault)
            ScanAcceptButton.IsDefault = true;
        Reanchor(restartSame: false);
    }

    /// <summary>
    /// Right skips, Left goes back, Esc stops. Enter keeps the current address via the default
    /// button, except while the through-channel box is focused, where Enter would otherwise keep
    /// an address the moment the number was being edited.
    /// </summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_scanning)
            return;

        if (e.Key == Key.Escape)
        {
            StopScan();
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBox)
        {
            if (e.Key is Key.Enter or Key.Return)
            {
                ApplyThroughChannel(restoreDefault: false);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Right)
        {
            ScanSkip_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            ScanBack_Click(sender, e);
            e.Handled = true;
        }
    }

    private void OnAddressProbeColour(int token, int step)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!IsLoaded || token != _probeToken || !_scanning || _scanChannel < 1)
                return;

            string colour = step switch
            {
                0 => "red",
                1 => "green",
                2 => "blue",
                3 => "white",
                _ => "",
            };
            if (colour.Length > 0)
                ShowScanStatus(colour);
        });
    }

    /// <summary>
    /// Keeps the candidate on stage when it still fits, and moves when the layout or the through
    /// channel has pushed it out of range. A layout change replays the colour cycle so the new
    /// channel order is visible straight away.
    /// </summary>
    private void Reanchor(bool restartSame)
    {
        if (CurrentFits())
        {
            if (restartSame)
                ShowCandidate(_scanChannel);
            else
                RefreshScanButtons();
            return;
        }

        int origin = _scanChannel >= 1 ? _scanChannel : _scanReached;
        int? next = NextFree(origin) ?? PreviousFree(origin > 0 ? origin : _scanThrough + 1);
        ShowCandidate(next);
    }

    private void ShowCandidate(int? start)
    {
        if (start is not int channel)
        {
            _scanChannel = 0;
            _probeToken = -1;
            _engine.StopPatchTest();
            ScanStatusText.Text = _scanThrough >= 512
                ? "Nothing left through channel 512."
                : $"Nothing left through channel {_scanThrough}. Raise Through channel to look further.";
            RefreshScanButtons();
            return;
        }

        _scanChannel = channel;
        _scanReached = channel;
        ShowScanStatus("red");
        RefreshScanButtons();
        var probe = new Fixture
        {
            StartChannel = channel,
            Layout = ScanLayout,
        };
        probe.Normalise();
        _probeToken = _engine.RunAddressProbe(probe);
    }

    private void ShowScanStatus(string colour)
    {
        int last = _scanChannel + ScanWidth - 1;
        ScanStatusText.Text = $"Trying ch {_scanChannel}-{last}, {colour}";
    }

    private void RefreshScanButtons()
    {
        bool onCandidate = _scanChannel >= 1;
        ScanAcceptButton.IsEnabled = onCandidate;
        ScanSkipButton.IsEnabled = onCandidate;
        int before = onCandidate ? _scanChannel : _scanThrough + 1;
        ScanBackButton.IsEnabled = PreviousFree(before) != null;
    }

    private void StopScan()
    {
        if (!_scanning)
            return;

        _scanning = false;
        _scanChannel = 0;
        _probeToken = -1;
        _engine.StopPatchTest();

        ScanPanel.Visibility = Visibility.Collapsed;
        FixtureDetail.Visibility = Visibility.Visible;
        ScanAcceptButton.IsDefault = false;
        SaveButton.IsDefault = true;
        CancelButton.IsCancel = true;

        if (_lastFound != null && _fixtures.Contains(_lastFound))
        {
            _suspend = true;
            FixtureList.SelectedIndex = _fixtures.IndexOf(_lastFound);
            _suspend = false;
        }

        LoadFixtureDetail();

        if (_lastFound != null)
        {
            FixtureNameBox.Focus();
            FixtureNameBox.SelectAll();
        }
    }

    private bool CurrentFits()
    {
        if (_scanChannel < 1 || _scanChannel > _scanThrough)
            return false;

        int width = ScanWidth;
        return _scanChannel + width - 1 <= 512 && RangeFree(_scanChannel, width);
    }

    /// <summary>Next aligned start channel above <paramref name="after"/> that no light already occupies.</summary>
    private int? NextFree(int after)
    {
        int width = ScanWidth;
        int start = after + 1;
        if (start < 1)
            start = 1;

        int remainder = (start - 1) % width;
        if (remainder != 0)
            start += width - remainder;

        for (; start <= _scanThrough && start + width - 1 <= 512; start += width)
        {
            if (RangeFree(start, width))
                return start;
        }

        return null;
    }

    /// <summary>Previous aligned start channel below <paramref name="before"/> that no light already occupies.</summary>
    private int? PreviousFree(int before)
    {
        int width = ScanWidth;
        int start = before - 1;
        if (start > _scanThrough)
            start = _scanThrough;
        if (start < 1)
            return null;

        int remainder = (start - 1) % width;
        if (remainder != 0)
            start -= remainder;

        for (; start >= 1; start -= width)
        {
            if (start <= _scanThrough && start + width - 1 <= 512 && RangeFree(start, width))
                return start;
        }

        return null;
    }

    private bool RangeFree(int start, int width)
    {
        int last = start + width - 1;
        foreach (var fixture in _fixtures)
        {
            int fixtureLast = fixture.StartChannel + fixture.ChannelCount - 1;
            if (start <= fixtureLast && fixture.StartChannel <= last)
                return false;
        }

        return true;
    }

    private void RemoveFixture_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedFixture is not { } fixture)
            return;

        int index = FixtureList.SelectedIndex;
        _fixtures.Remove(fixture);
        foreach (var group in _groups)
            group.FixtureIds.Remove(fixture.Id);

        RebuildFixtureList(index);
        RebuildMembership();
        RefreshWarnings();
    }

    // ---------------------------------------------------------------- groups

    private LightGroup? SelectedGroup => (GroupList.SelectedItem as ListBoxItem)?.Tag as LightGroup;

    private void RebuildGroupList(int select)
    {
        _suspend = true;
        GroupList.Items.Clear();
        foreach (var group in _groups)
            GroupList.Items.Add(new ListBoxItem { Content = DescribeGroup(group), Tag = group });
        _suspend = false;

        GroupList.SelectedIndex = _groups.Count == 0 ? -1 : Math.Clamp(select, 0, _groups.Count - 1);
        LoadGroupDetail();
    }

    private string DescribeGroup(LightGroup group)
    {
        int count = group.FixtureIds.Count(id => _fixtures.Any(f => f.Id == id));
        string lights = count == 1 ? "1 light" : $"{count} lights";
        string pulse = group.Pulse == PulseModes.Breathe ? ", breathing" : "";
        return $"{group.DisplayName}  —  {ColourSources.Label(group.Source)}{pulse}, {lights}";
    }

    private void LoadGroupDetail()
    {
        _suspend = true;
        var group = SelectedGroup;

        GroupDetail.IsEnabled = group != null;
        RemoveGroupButton.IsEnabled = group != null;
        GroupNameBox.Text = group?.Name ?? "";
        ComboBoxes.SelectByTag(GroupSourceBox, group?.Source ?? ColourSources.Slide);
        ComboBoxes.SelectByTag(GroupPulseBox, group?.Pulse ?? PulseModes.Off);
        GroupDepthSlider.Value = group?.PulseDepthPercent ?? 40;

        _suspend = false;

        RebuildMembership();
        UpdateGroupHint();
        UpdatePulseFields();
    }

    private void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suspend)
            LoadGroupDetail();
    }

    private void GroupField_Changed(object sender, RoutedEventArgs e)
    {
        if (_suspend || SelectedGroup is not { } group)
            return;

        group.Name = GroupNameBox.Text;
        group.Source = ComboBoxes.SelectedTag(GroupSourceBox, ColourSources.Slide);
        group.Pulse = PulseModes.Normalise(ComboBoxes.SelectedTag(GroupPulseBox, ColourSources.Slide));

        if (GroupList.SelectedItem is ListBoxItem item)
            item.Content = DescribeGroup(group);
        UpdateGroupHint();
        UpdatePulseFields();
        RefreshWarnings();
    }

    /// <summary>
    /// Depth is meaningless on a steady group, so it follows the mode rather than sitting there
    /// inviting a change that would do nothing.
    /// </summary>
    private void UpdatePulseFields()
    {
        bool breathing = SelectedGroup?.Pulse == PulseModes.Breathe;
        GroupDepthLabel.IsEnabled = breathing;
        GroupDepthSlider.IsEnabled = breathing;
        GroupDepthValue.Text = breathing ? $"{(int)GroupDepthSlider.Value}%" : "";
    }

    private void GroupDepth_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suspend || SelectedGroup is not { } group)
            return;

        group.PulseDepthPercent = (int)GroupDepthSlider.Value;
        GroupDepthValue.Text = $"{group.PulseDepthPercent}%";
    }

    private void UpdateGroupHint()
    {
        if (SelectedGroup?.Pulse == PulseModes.Breathe)
        {
            GroupHintText.Text =
                "Rides this group's brightness on the bass in the audio feed chosen in Settings → Breathe. "
                + "The colour still comes from the source above — only the intensity moves.";
            return;
        }

        GroupHintText.Text = SelectedGroup?.Source switch
        {
            ColourSources.Screen => "Samples the display chosen in Settings → Follow screen, continuously.",
            ColourSources.Manual => "Holds a fixed colour. Select this group in the main window and click a swatch to change it.",
            ColourSources.Off => "These lights are held at zero while other groups keep running.",
            ColourSources.Slide => "Takes the dominant colour of each slide as it goes live, from ProPresenter or Proclaim.",
            _ => "",
        };
    }

    private void AddGroup_Click(object sender, RoutedEventArgs e)
    {
        _groups.Add(new LightGroup { Name = $"Group {_groups.Count + 1}" });
        RebuildGroupList(_groups.Count - 1);
        RefreshWarnings();

        GroupNameBox.Focus();
        GroupNameBox.SelectAll();
    }

    private void RemoveGroup_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGroup is not { } group)
            return;

        int index = GroupList.SelectedIndex;
        _groups.Remove(group);
        RebuildGroupList(index);
        RefreshWarnings();
    }

    // ------------------------------------------------------------ membership

    private void RebuildMembership()
    {
        _suspend = true;
        MembershipPanel.Children.Clear();

        var group = SelectedGroup;
        if (group != null)
        {
            if (_fixtures.Count == 0)
            {
                MembershipPanel.Children.Add(new TextBlock
                {
                    Text = "Add a light on the left first.",
                    Foreground = Brushes.Gray,
                });
            }
            else
            {
                foreach (var fixture in _fixtures)
                {
                    var check = new WpfCheckBox
                    {
                        Content = fixture.Describe(),
                        Tag = fixture.Id,
                        Margin = new Thickness(0, 2, 0, 2),
                        IsChecked = group.FixtureIds.Contains(fixture.Id),
                    };
                    check.Checked += Membership_Changed;
                    check.Unchecked += Membership_Changed;
                    MembershipPanel.Children.Add(check);
                }
            }
        }

        _suspend = false;
    }

    /// <summary>Keeps the checkbox captions in step while a light is being renamed or re-patched.</summary>
    private void RelabelMembership()
    {
        foreach (var check in MembershipPanel.Children.OfType<WpfCheckBox>())
        {
            var fixture = _fixtures.FirstOrDefault(f => f.Id == (string)check.Tag);
            if (fixture != null)
                check.Content = fixture.Describe();
        }
    }

    private void Membership_Changed(object sender, RoutedEventArgs e)
    {
        if (_suspend || SelectedGroup is not { } group)
            return;

        group.FixtureIds = MembershipPanel.Children.OfType<WpfCheckBox>()
            .Where(c => c.IsChecked == true)
            .Select(c => (string)c.Tag)
            .ToList();

        if (GroupList.SelectedItem is ListBoxItem item)
            item.Content = DescribeGroup(group);
        RefreshWarnings();
    }

    // -------------------------------------------------------------- warnings

    /// <summary>
    /// Non-blocking advice. Overlapping patches and orphaned lights are both legal — the frame
    /// merges highest-takes-precedence — but they're nearly always a mistake worth pointing at.
    /// </summary>
    private void RefreshWarnings()
    {
        var messages = new List<string>();

        var overlaps = _fixtures
            .SelectMany(f => Enumerable.Range(f.StartChannel, f.ChannelCount).Select(ch => (ch, f)))
            .GroupBy(x => x.ch)
            .Where(g => g.Select(x => x.f).Distinct().Count() > 1)
            .SelectMany(g => g.Select(x => x.f))
            .Distinct()
            .ToList();
        if (overlaps.Count > 0)
        {
            messages.Add("These lights share DMX channels and will move together: "
                       + string.Join(", ", overlaps.Select(f => f.Name)));
        }

        if (_fixtures.Any(f => f.StartChannel + f.ChannelCount - 1 > 512))
        {
            messages.Add("A light runs past channel 512 — its last channels won't be sent.");
        }

        var orphans = _fixtures.Where(f => !_groups.Any(g => g.FixtureIds.Contains(f.Id))).ToList();
        if (orphans.Count > 0)
        {
            messages.Add("Not in any group, so they'll stay dark: "
                       + string.Join(", ", orphans.Select(f => f.Name)));
        }

        WarningText.Text = string.Join("\n", messages);
        WarningText.Visibility = messages.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ save

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // Drop a search or a flash before the rig reloads, so the stage returns to the saved look
        // instead of holding the last candidate open through the reload.
        _probeToken = -1;
        _engine.StopPatchTest();

        // Blank names make the group editor and the main window's picker unusable, so fill them in
        // rather than refusing to save.
        for (int i = 0; i < _fixtures.Count; i++)
            if (string.IsNullOrWhiteSpace(_fixtures[i].Name))
                _fixtures[i].Name = $"Light {i + 1}";
        for (int i = 0; i < _groups.Count; i++)
            if (string.IsNullOrWhiteSpace(_groups[i].Name))
                _groups[i].Name = $"Group {i + 1}";

        _settings.Fixtures = _fixtures;
        _settings.Groups = _groups;
        _settings.MigrateRig();
        _settings.Save();
        _engine.ReloadRig();

        DialogResult = true;
    }
}
