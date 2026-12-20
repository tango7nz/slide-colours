using System.Windows;
using System.Windows.Controls;
using SlideColours.Services;
using SlideColours.Ui;
using WpfComboBoxItem = System.Windows.Controls.ComboBoxItem;

namespace SlideColours;

public partial class SettingsWindow
{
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

        ComboBoxes.SelectByTag(AudioDeviceBox, saved);
    }

    /// <summary>
    /// Switching device takes effect straight away rather than on Save, because the whole point of
    /// the meter below is to try one and watch what it does.
    /// </summary>
    private void AudioDevice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded)
            return;
        _settings.AudioDeviceId = ComboBoxes.SelectedTag(AudioDeviceBox);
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
}
