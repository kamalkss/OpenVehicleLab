using System.Globalization;
using OpenVehicleLab.Desktop.Car.Wizard;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>
/// Asked once before any G4 reading. With the engine off and too little voltage nothing is asked of the car, as the
/// guided reading does. An adapter that cannot measure does not stop the reading.
/// </summary>
internal static class BatteryGuard
{
    /// <exception cref="InvalidOperationException">The battery is too low to start.</exception>
    public static async Task RequireAsync(IEnhancedLink link, bool engineRunning, CancellationToken cancellationToken)
    {
        double? volts = await link.ReadBatteryVoltageAsync(cancellationToken);
        if (!engineRunning && volts < ConnectWizardModel.LowestVolts)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"Car battery is below {ConnectWizardModel.LowestVolts:0.0} V with the engine off; charge the battery before scanning (measured {volts:0.0} V)."));
        }
    }
}
