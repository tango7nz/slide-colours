using System.Windows.Controls;

namespace SlideColours.Ui;

/// <summary>
/// Combo boxes in this app store their value on <see cref="ComboBoxItem.Tag"/>. These helpers
/// pick and read that tag so each window does not keep its own copy.
/// </summary>
internal static class ComboBoxes
{
    public static void SelectByTag(ComboBox box, string tag, string? fallbackTag = null)
    {
        foreach (ComboBoxItem item in box.Items)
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

    public static string SelectedTag(ComboBox box, string fallback = "") =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;
}
