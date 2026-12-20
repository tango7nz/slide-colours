using System.Windows;
using System.Windows.Controls;
using SlideColours.Models;
using SlideColours.Services;
using SlideColours.Ui;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfComboBoxItem = System.Windows.Controls.ComboBoxItem;

namespace SlideColours;

public partial class SettingsWindow
{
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

        ComboBoxes.SelectByTag(MidiPortBox, saved);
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
            FillSceneBox(row.Scene, ComboBoxes.SelectedTag(row.Scene));
        }
    }

    private bool TryReadMidi(out string mode, out string port, out List<MidiMapping> maps, out string? error)
    {
        mode = MidiVirtualRadio.IsChecked == true ? MidiModes.Virtual
            : MidiPortRadio.IsChecked == true ? MidiModes.Port
            : MidiModes.Off;
        port = ComboBoxes.SelectedTag(MidiPortBox);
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

            string action = ComboBoxes.SelectedTag(row.Action);
            string sceneId = ComboBoxes.SelectedTag(row.Scene);
            if (action == MidiActions.Scene && sceneId.Length == 0)
            {
                error = "Choose a scene for each signal, or pick Output on, Output off or Output toggle instead.";
                return false;
            }

            maps.Add(new MidiMapping
            {
                Kind = ComboBoxes.SelectedTag(row.Kind),
                Channel = int.TryParse(ComboBoxes.SelectedTag(row.Channel), out int channel) ? channel : 0,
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
        ComboBoxes.SelectByTag(kind, MidiKinds.Normalise(map.Kind));

        var channel = new WpfComboBox { Margin = new Thickness(0, 2, 4, 2), MinWidth = 70 };
        channel.Items.Add(new WpfComboBoxItem { Tag = "0", Content = "Any channel" });
        for (int n = 1; n <= 16; n++)
            channel.Items.Add(new WpfComboBoxItem { Tag = n.ToString(), Content = $"Ch {n}" });
        ComboBoxes.SelectByTag(channel, Math.Clamp(map.Channel, 0, 16).ToString());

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
            string selected = ComboBoxes.SelectedTag(kind);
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
        ComboBoxes.SelectByTag(action, MidiActions.Normalise(map.Action));

        var scene = new WpfComboBox { Margin = new Thickness(0, 2, 4, 2), MinWidth = 90 };
        FillSceneBox(scene, map.SceneId);
        scene.Visibility = MidiActions.Normalise(map.Action) == MidiActions.Scene ? Visibility.Visible : Visibility.Collapsed;
        action.SelectionChanged += (_, _) =>
            scene.Visibility = ComboBoxes.SelectedTag(action) == MidiActions.Scene ? Visibility.Visible : Visibility.Collapsed;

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
        ComboBoxes.SelectByTag(box, selectedId);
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
