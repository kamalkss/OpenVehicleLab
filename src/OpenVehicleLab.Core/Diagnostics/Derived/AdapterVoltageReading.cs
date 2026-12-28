using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>
/// Battery voltage measured by the adapter itself (ATRV), not by an ECU. No recording contains one yet: this is the input
/// that <see cref="DerivedSignalCatalog.SupplyVoltageDrop"/> waits for.
/// </summary>
public sealed record AdapterVoltageReading(
    FixedPointValue Volts,
    int ClockSegmentId,
    long TimestampTicks,
    DiagnosticEvidenceReference EvidenceReference);
