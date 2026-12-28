using OpenVehicleLab.Desktop.Controls.Instruments;

namespace OpenVehicleLab.Desktop.Cockpit;

/// <summary>One gauge at one moment. Only a state that has a reading carries a value.</summary>
internal sealed record CockpitReading(GaugeVisualState State, decimal? Value = null);
