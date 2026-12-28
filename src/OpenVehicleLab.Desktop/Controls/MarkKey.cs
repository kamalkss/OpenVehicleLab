using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace OpenVehicleLab.Desktop.Controls;

/// <summary>Space marks a moment of a recording, but never takes the key from a control that uses it.</summary>
internal static class MarkKey
{
    public static bool IsPress(KeyEventArgs e) =>
        !e.Handled && e.Key == Key.Space && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None && !BelongsTo(e.OriginalSource);

    /// <summary>The key can start on a part of a control, such as the text on a button, so the parts around it count too.</summary>
    internal static bool BelongsTo(object source)
    {
        for (var part = source as DependencyObject; part is not null; part = Parent(part))
        {
            if (part is ButtonBase or TextBoxBase or PasswordBox or ComboBox or ComboBoxItem or ListBox or ListBoxItem
                or MenuItem or TreeViewItem or Slider or DataGridCell or TabItem)
            {
                return true;
            }
        }

        return false;
    }

    private static DependencyObject? Parent(DependencyObject part) =>
        (part is Visual or Visual3D ? VisualTreeHelper.GetParent(part) : null) ?? LogicalTreeHelper.GetParent(part);
}
