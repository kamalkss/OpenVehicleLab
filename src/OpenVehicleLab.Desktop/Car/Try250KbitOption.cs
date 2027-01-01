using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>The opt-in to also look for a car on CAN 250 kbit/s. Unticked unless the person ticks it.</summary>
internal sealed class Try250KbitOption : CheckBox
{
    public Try250KbitOption()
    {
        Content = "Also try 250 kbit/s CAN (ATSP8/ATSP9)";
        ToolTip = "Only for an older car that uses 250 kbit/s CAN. On a 500 kbit/s car a wrong speed can cause bus errors.";
        Visibility = Visibility.Collapsed;
        VerticalAlignment = VerticalAlignment.Center;
        Margin = new Thickness(0, 4, 8, 0);
    }

    /// <summary>Shown only for a car whose connection type the app looks for.</summary>
    public void ShowFor(CarProfile? car) =>
        Visibility = car is { IsBlocked: true, CanDetectProtocol: true } ? Visibility.Visible : Visibility.Collapsed;

    public CarProfile Apply(CarProfile car)
    {
        ArgumentNullException.ThrowIfNull(car);
        return car with { Try250Kbit = IsChecked == true };
    }
}
