namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>Only readings with exactly the same key are ever compared.</summary>
internal readonly record struct RegimeKey(string Ecu, string SignalId, string Subject, string Unit, OperatingRegime Regime);
