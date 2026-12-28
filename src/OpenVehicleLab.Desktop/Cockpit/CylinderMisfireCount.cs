using OpenVehicleLab.Desktop.Controls.Instruments;

namespace OpenVehicleLab.Desktop.Cockpit;

/// <summary>Misfires of one cylinder. A cylinder that was not read has no entry.</summary>
internal sealed record CylinderMisfireCount(int Cylinder, int Count, GaugeVisualState State);
