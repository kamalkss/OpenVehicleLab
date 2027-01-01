using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>
/// The make group of a car of any make. It is the person's own choice and is never checked against the car: it only
/// decides which module names and which module addresses are used.
/// </summary>
internal sealed class MakeGroupPicker : ComboBox
{
    public MakeGroupPicker()
    {
        MinWidth = 300;
        HorizontalAlignment = HorizontalAlignment.Left;
        ItemsSource = Enum.GetValues<CarBrandFamily>().Select(CarBrandFamilies.Name).ToArray();
        SelectedIndex = 0;
        Visibility = Visibility.Collapsed;
        ToolTip = "Which make is it? Your choice only names the car's modules. The app cannot check it.";
        AutomationProperties.SetName(this, "Make group, chosen by you");
    }

    public void ShowFor(CarProfile? car) => Visibility = car is { IsGeneric: true } ? Visibility.Visible : Visibility.Collapsed;

    public CarProfile Apply(CarProfile car) => car.IsGeneric ? car with { BrandFamily = (CarBrandFamily)SelectedIndex } : car;
}
