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
        ImportSettings(defaults, SettingsSections.All);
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
        // Keep what's on screen, including unsaved edits, then overlay only the chosen sections.
        if (!Apply(persist: false))
            return;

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

        if (AskImportSections(dialog.FileName, loaded) is not { } sections)
            return;

        ImportSettings(loaded, sections);
    }

    /// <summary>
    /// Lets the operator pick which parts of the file to bring in. All sections start ticked, so
    /// loading everything is still one click. Returns null when the dialog is cancelled.
    /// </summary>
    private SettingsSections? AskImportSections(string path, AppSettings loaded)
    {
        SettingsSections? chosen = null;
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

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Choose what to load from {Path.GetFileName(path)}. Unchecked sections stay as they are.",
            TextWrapping = TextWrapping.Wrap,
            Width = 420,
            Margin = new Thickness(0, 0, 0, 4),
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"This file has {loaded.Fixtures.Count} light(s) in {loaded.Groups.Count} group(s), " +
                   $"and {loaded.Scenes.Count} scene(s).",
            TextWrapping = TextWrapping.Wrap,
            Width = 420,
            Foreground = System.Windows.Media.Brushes.Gray,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var boxes = new List<(SettingsSections Section, CheckBox Box)>();
        void AddSection(SettingsSections section, string label)
        {
            var box = new CheckBox
            {
                Content = label,
                IsChecked = true,
                Margin = new Thickness(0, 2, 0, 2),
            };
            boxes.Add((section, box));
            panel.Children.Add(box);
        }

        AddSection(SettingsSections.Lights, "Lights");
        AddSection(SettingsSections.Groups, "Groups");
        AddSection(SettingsSections.Scenes, "Scenes");
        AddSection(SettingsSections.Output, "DMX output");
        AddSection(SettingsSections.Colour, "Colour");
        AddSection(SettingsSections.Startup, "Startup");
        AddSection(SettingsSections.Screen, "Follow screen");
        AddSection(SettingsSections.Audio, "Breathe");
        AddSection(SettingsSections.ProPresenter, "ProPresenter");
        AddSection(SettingsSections.Proclaim, "Proclaim");
        AddSection(SettingsSections.Midi, "MIDI");
        AddSection(SettingsSections.Remote, "Remote control");
        AddSection(SettingsSections.Updates, "Updates");

        var hint = new TextBlock
        {
            Text = "Groups and scenes refer to lights and groups by id. Load lights with groups, and groups with scenes, unless this machine already has the same ids.",
            TextWrapping = TextWrapping.Wrap,
            Width = 420,
            Foreground = System.Windows.Media.Brushes.Gray,
            Margin = new Thickness(0, 8, 0, 0),
        };
        panel.Children.Add(hint);

        var selectRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var selectAll = new Button
        {
            Content = "Select all",
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 8, 0),
        };
        var selectNone = new Button
        {
            Content = "Select none",
            Padding = new Thickness(10, 4, 10, 4),
        };
        selectAll.Click += (_, _) =>
        {
            foreach (var (_, box) in boxes)
                box.IsChecked = true;
        };
        selectNone.Click += (_, _) =>
        {
            foreach (var (_, box) in boxes)
                box.IsChecked = false;
        };
        selectRow.Children.Add(selectAll);
        selectRow.Children.Add(selectNone);
        panel.Children.Add(selectRow);

        var import = new Button
        {
            Content = "Import",
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0),
            MinWidth = 80,
            IsDefault = true,
        };
        var cancel = new Button
        {
            Content = "Cancel",
            Padding = new Thickness(12, 5, 12, 5),
            MinWidth = 80,
            IsCancel = true,
        };

        void RefreshImportEnabled()
        {
            import.IsEnabled = boxes.Any(entry => entry.Box.IsChecked == true);
        }

        foreach (var (_, box) in boxes)
        {
            box.Checked += (_, _) => RefreshImportEnabled();
            box.Unchecked += (_, _) => RefreshImportEnabled();
        }

        import.Click += (_, _) =>
        {
            SettingsSections sections = SettingsSections.None;
            foreach (var (section, box) in boxes)
                if (box.IsChecked == true)
                    sections |= section;
            if (sections == SettingsSections.None)
                return;
            chosen = sections;
            window.DialogResult = true;
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        buttons.Children.Add(import);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        window.Content = panel;

        window.ShowDialog();
        return chosen;
    }

    /// <summary>
    /// Overwrites the chosen sections of the live settings with <paramref name="incoming"/> and
    /// brings every service that reads them back into line. The pill's on-screen position is kept:
    /// it belongs to this screen, and a file from another machine could otherwise drop it off the edge.
    /// </summary>
    private void ImportSettings(AppSettings incoming, SettingsSections sections)
    {
        double left = _settings.WindowLeft, top = _settings.WindowTop;
        _settings.CopySections(incoming, sections);
        _settings.WindowLeft = left;
        _settings.WindowTop = top;

        if (!_settings.Save())
        {
            WpfMessageBox.Show(this,
                "Couldn't save settings. The lights will keep using these values until the app closes, but they may not be here next time.",
                "Slide Colours", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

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
