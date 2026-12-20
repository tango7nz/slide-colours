using System.Diagnostics;
using System.Windows;
using SlideColours.Services;
using WpfMessageBox = System.Windows.MessageBox;

namespace SlideColours;

public partial class SettingsWindow
{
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
}
