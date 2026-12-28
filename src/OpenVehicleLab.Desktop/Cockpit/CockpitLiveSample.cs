namespace OpenVehicleLab.Desktop.Cockpit;

/// <summary>The newest valid number of one signal while a car or the simulator is read.</summary>
internal sealed record CockpitLiveSample(string SignalId, decimal Value, bool IsStale);
