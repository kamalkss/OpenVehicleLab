using System.Collections.Immutable;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>One analysed recording with what must match before it may be compared with another one.</summary>
/// <param name="VehicleKey">Local name of the car. Never a VIN or a registration plate.</param>
/// <param name="IsUserDesignatedHealthy">Set only when the user said so. The app never assumes that a car was healthy.</param>
/// <param name="AdapterFamily">Kind of adapter, for example "esp32", "usb-obd" or "ble-obd".</param>
/// <param name="ReferenceCategory"><see cref="ReferenceRecordingCategory.BatteryAndCharging"/> marks a recording with electrical load.</param>
/// <param name="GarageSlotId">Tells two cars of one model apart. Null for recordings made without it.</param>
/// <param name="HasElectricalLoad">The same mark, set directly. The car does not report whether lights or heaters are on.</param>
public sealed record BaselineSessionSnapshot(
    string SessionId,
    DateTimeOffset RecordedUtc,
    EvidenceOrigin EvidenceOrigin,
    string VehicleKey,
    bool IsUserDesignatedHealthy,
    string AdapterFamily,
    ImmutableArray<ObdCalibrationId> CalibrationIds,
    DiagnosticInvestigationReport Report,
    ReferenceRecordingCategory ReferenceCategory = ReferenceRecordingCategory.None,
    bool HasElectricalLoad = false,
    string? GarageSlotId = null)
{
    internal bool IsLoadTagged => HasElectricalLoad || ReferenceCategory == ReferenceRecordingCategory.BatteryAndCharging;
}
