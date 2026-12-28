using System.Windows;
using System.Windows.Media;

namespace OpenVehicleLab.Desktop.Controls.Chrome;

/// <summary>The icon a navigation rail tab draws beside its header. The header stays plain text.</summary>
internal static class RailIcon
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.RegisterAttached(
        "Data", typeof(Geometry), typeof(RailIcon), new PropertyMetadata(null));

    public static Geometry? GetData(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (Geometry?)element.GetValue(DataProperty);
    }

    public static void SetData(DependencyObject element, Geometry? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(DataProperty, value);
    }
}
