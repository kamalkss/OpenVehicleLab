namespace OpenVehicleLab.Desktop.Controls.Instruments;

/// <summary>What a cockpit gauge may show. Caution and Fault come from the car's own counts and limits, never from the app.</summary>
public enum GaugeVisualState
{
    Valid,
    Caution,
    Fault,
    Missing,
    NotRead,
}
