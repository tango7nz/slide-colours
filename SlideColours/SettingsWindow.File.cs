using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Microsoft.Win32;
using SlideColours.Models;
using SlideColours.Services;
using WpfMessageBox = System.Windows.MessageBox;

namespace SlideColours;

public partial class SettingsWindow
{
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

        _opened = _settings.Clone();
        _rigSaved = false;
        _scenesSaved = false;
    }
}
