using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Builds a grouped sensor overview table and per-sensor measurement history from an offline investigation report.
/// Groups strictly by (Named ECU, Service, Signal, Frame) so unidentified ECUs and freeze-frames never merge,
/// distinguishes Supported (Measured / Not Measured / Undecoded), Unsupported, Unavailable, Unknown,
/// Enhanced Required, and External Measurement Required, and never reports unsupported values as zero.
/// </summary>
public static class DiagnosticSensorCatalogBuilder
{
    /// <summary>Words for a current-value reply such as "41 1C 06", or null when it cannot be described.</summary>
    internal static string? DescribeState(DecodedDiagnosticMeasurement measurement)
    {
        string hex = measurement.ServiceReplyHex;
        if (measurement.ServiceId != 0x01 || hex.Length < 6 || hex.Length % 2 != 0
            || !hex.All(Uri.IsHexDigit) || !hex.StartsWith("41", StringComparison.Ordinal))
        {
            return null;
        }

        byte[] bytes = Convert.FromHexString(hex);
        return bytes[1] == measurement.ParameterId && ObdStatusText.TryDescribe(bytes[1], bytes.AsSpan(2), out string? text)
            ? text
            : null;
    }

    internal static string NameSensor(DecodedDiagnosticMeasurement measurement, string? words) =>
        words is not null && ObdStatusText.Name(measurement.ParameterId) is { } plain
            ? $"{plain} (PID {measurement.ParameterId:X2})"
            : FormatSignalName(measurement.SignalId);

    internal static string DescribeFuelSystem(ObdFuelSystemStatus status) =>
        $"Sys1: {ObdFuelSystemStatus.FormatStateSummary(status.System1State)} | Sys2: {ObdFuelSystemStatus.FormatStateSummary(status.System2State)}";

    public static ImmutableArray<DiagnosticSensorCatalogRow> Build(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        Dictionary<string, List<string>> dtcsBySignal = BuildDtcLookup(report);
        Dictionary<string, List<string>> findingsBySignal = BuildFindingLookup(report);
        Dictionary<int, ClockSegment> clockLookup = BuildClockLookup(report);
        Dictionary<long, ProvenanceVerification> ecuVerifByAppend = BuildVerificationLookup(report);

        var rows = ImmutableArray.CreateBuilder<DiagnosticSensorCatalogRow>();
        var coveredSignalPids = new HashSet<(string Ecu, byte ServiceId, byte Pid)>();

        // 1. Group single-value measurements strictly by (NamedECU, ServiceId, SignalId, FrameNumber).
        // Unidentified/blank ECUs are NEVER merged under a shared synthetic identity.
        int anonCounter = 0;
        var oxygenDecoded = report.OxygenSensorReadings.IsDefaultOrEmpty
            ? []
            : report.OxygenSensorReadings.Select(static o => (o.SourceEcu, o.ServiceId, o.ParameterId, o.FrameNumber)).ToHashSet();
        var groupedMeasurements = report.DecodedMeasurements
            .Where(m => m.Value is not null || !oxygenDecoded.Contains((m.SourceEcu, m.ServiceId, m.ParameterId, m.FrameNumber)))
            .GroupBy(m =>
            {
                bool hasNamedEcu = !string.IsNullOrWhiteSpace(m.SourceEcu);
                string ecuKey = hasNamedEcu ? m.SourceEcu!.Trim() : $"__anon_{anonCounter++}";
                return (HasNamedEcu: hasNamedEcu, EcuKey: ecuKey, m.ServiceId, m.SignalId, m.FrameNumber);
            });

        foreach (var group in groupedMeasurements)
        {
            DecodedDiagnosticMeasurement[] items = group.ToArray();
            DecodedDiagnosticMeasurement latest = items[^1];
            bool isAnon = !group.Key.HasNamedEcu;
            string ecuDisplay = isAnon ? "(unknown ECU — unmerged)" : group.Key.EcuKey;
            byte? frame = group.Key.FrameNumber;
            string serviceDisplay = FormatServiceContext(group.Key.ServiceId, frame);
            string paramDisplay = latest.EnhancedIdentifier16.HasValue
                ? $"S{group.Key.ServiceId:X2} DID 0x{latest.EnhancedIdentifier16.Value:X4}"
                : frame.HasValue
                    ? $"S{group.Key.ServiceId:X2} PID 0x{latest.ParameterId:X2} (FF#{frame.Value})"
                    : $"S{group.Key.ServiceId:X2} PID 0x{latest.ParameterId:X2}";

            DecodedDiagnosticMeasurement[] validItems = items
                .Where(static m => m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true })
                .ToArray();

            DecodedDiagnosticMeasurement latestWithValue = validItems.Length > 0 ? validItems[^1] : latest;
            DiagnosticSensorAvailabilityState availState = MapMeasurementAvailability(latestWithValue);
            string availDisplay = FormatAvailability(availState);
            string valueDisplay = latestWithValue.Validity == SampleValidity.Valid && latestWithValue.Value is { IsInitialized: true } fp
                ? FormatFixedPoint(fp)
                : latestWithValue.Availability == CapabilityAvailability.Unsupported
                    ? "(unsupported)"
                    : latestWithValue.Validity == SampleValidity.Missing
                        ? "(unavailable)"
                        : "(invalid)";

            // A list or a choice has no number; show the newest reply in words if every part of it is known.
            string? words = validItems.Length == 0 ? DescribeState(latest) : null;
            if (words is not null)
            {
                availState = DiagnosticSensorAvailabilityState.SupportedDecoded;
                availDisplay = FormatAvailability(availState);
                valueDisplay = words;
            }

            // The time, raw reply and validity belong to the value on screen, not to a later reply without one.
            DecodedDiagnosticMeasurement shown = words is null ? latestWithValue : latest;
            if (shown != latest)
            {
                availDisplay += latest.Validity == SampleValidity.Invalid
                    ? "; the newest reply was damaged"
                    : "; the newest reply had no value";
            }

            if (!isAnon && report.CapabilitySummaries.Any(c => c.SourceEcu == group.Key.EcuKey
                    && c.ServiceId == group.Key.ServiceId && c.UnsupportedParameters.Contains(latest.ParameterId))
                && (words is not null || validItems.Length > 0))
            {
                availDisplay = "Car lists it as not supported, but it answered";
            }

            string displayName = NameSensor(latest, words);

            string minDisplay = "-";
            string maxDisplay = "-";
            if (validItems.Length >= 2)
            {
                FixedPointValue minFp = validItems.Select(static m => m.Value!.Value).OrderBy(ToDouble).First();
                FixedPointValue maxFp = validItems.Select(static m => m.Value!.Value).OrderBy(ToDouble).Last();
                minDisplay = FormatFixedPoint(minFp);
                maxDisplay = FormatFixedPoint(maxFp);
            }
            else if (validItems.Length == 1)
            {
                minDisplay = FormatFixedPoint(validItems[0].Value!.Value);
                maxDisplay = minDisplay;
            }

            if (!isAnon)
            {
                coveredSignalPids.Add((group.Key.EcuKey, group.Key.ServiceId, latest.ParameterId));
            }

            rows.Add(new DiagnosticSensorCatalogRow(
                latest.SignalId,
                displayName,
                ResolveVehicleSystem(latest.SignalId),
                latest.EntityKind,
                ecuDisplay,
                group.Key.ServiceId,
                latest.ParameterId,
                frame,
                serviceDisplay,
                paramDisplay,
                valueDisplay,
                FormatRecordedTimestamp(shown.EvidenceReference, clockLookup),
                items.Length,
                minDisplay,
                maxDisplay,
                shown.Unit ?? (words is null ? "-" : "state"),
                availState,
                availDisplay,
                words is null ? shown.Validity.ToString() : "Valid",
                ResolveVerification(shown.EvidenceReference, ecuVerifByAppend),
                string.IsNullOrWhiteSpace(shown.RawResponseHex) ? "-" : shown.RawResponseHex,
                JoinOrDash(dtcsBySignal, latest.SignalId),
                JoinOrDash(findingsBySignal, latest.SignalId),
                shown.EvidenceReference?.AppendIndex,
                shown.EvidenceReference?.TimestampTicks,
                shown.EvidenceReference?.ClockSegmentId,
                isAnon));
        }

        // Readiness (PID 01) is held apart from the measurements.
        int monitorAnonCounter = 0;
        foreach (var group in (report.MonitorStatuses.IsDefaultOrEmpty ? [] : report.MonitorStatuses)
            .GroupBy(m => string.IsNullOrWhiteSpace(m.SourceEcu)
                ? (IsAnon: true, Ecu: $"__anon_monitor_{monitorAnonCounter++}")
                : (IsAnon: false, Ecu: m.SourceEcu.Trim())))
        {
            ObdMonitorStatus[] items = [.. group];
            ObdMonitorStatus latest = items[^1];
            bool readable = ObdStatusText.TryDescribe(0x01, latest.RawStatusBytes.AsSpan(), out string? words);
            if (!group.Key.IsAnon)
            {
                coveredSignalPids.Add((group.Key.Ecu, 0x01, 0x01));
            }

            rows.Add(new DiagnosticSensorCatalogRow(
                "obd.monitor_status", MonitorStatusName, "Emissions & Oxygen Sensors",
                DiagnosticEntityKind.EcuState, group.Key.IsAnon ? "(unknown ECU — unmerged)" : group.Key.Ecu, 0x01, 0x01, null,
                FormatServiceContext(0x01, null), "S01 PID 0x01",
                words ?? UnreadableReadiness, FormatRecordedTimestamp(latest.EvidenceReference, clockLookup), items.Length, "-", "-", "state",
                DiagnosticSensorAvailabilityState.SupportedDecoded, "Supported (Measured)", readable ? "Valid" : "Invalid",
                ResolveVerification(latest.EvidenceReference, ecuVerifByAppend), latest.RawResponseHex,
                JoinOrDash(dtcsBySignal, "obd.monitor_status"), JoinOrDash(findingsBySignal, "obd.monitor_status"),
                latest.EvidenceReference?.AppendIndex, latest.EvidenceReference?.TimestampTicks,
                latest.EvidenceReference?.ClockSegmentId, group.Key.IsAnon));
        }

        // 2. Include multi-field Fuel-System Status (PID 0x03) observations cleanly.
        int fsAnonCounter = 0;
        foreach (var group in report.FuelSystemStatuses.GroupBy(f =>
            (HasNamed: !string.IsNullOrWhiteSpace(f.SourceEcu),
             EcuKey: !string.IsNullOrWhiteSpace(f.SourceEcu) ? f.SourceEcu!.Trim() : $"__anon_fs_{fsAnonCounter++}",
             f.ServiceId,
             f.FrameNumber)))
        {
            ObdFuelSystemStatus[] items = group.ToArray();
            ObdFuelSystemStatus latest = items[^1];
            bool isAnon = !group.Key.HasNamed;
            string ecuDisplay = isAnon ? "(unknown ECU — unmerged)" : group.Key.EcuKey;
            if (!isAnon)
            {
                coveredSignalPids.Add((group.Key.EcuKey, group.Key.ServiceId, 0x03));
            }

            string summary = DescribeFuelSystem(latest);
            rows.Add(new DiagnosticSensorCatalogRow(
                "obd.fuel_system_status",
                FuelSystemStatusName,
                "Fuel Delivery & Injection",
                DiagnosticEntityKind.EcuState,
                ecuDisplay,
                group.Key.ServiceId,
                0x03,
                group.Key.FrameNumber,
                FormatServiceContext(group.Key.ServiceId, group.Key.FrameNumber),
                group.Key.FrameNumber.HasValue ? $"S{group.Key.ServiceId:X2} PID 0x03 (FF#{group.Key.FrameNumber.Value})" : $"S{group.Key.ServiceId:X2} PID 0x03",
                summary,
                FormatRecordedTimestamp(latest.EvidenceReference, clockLookup),
                items.Length,
                "-",
                "-",
                "state",
                DiagnosticSensorAvailabilityState.SupportedDecoded,
                "Supported (Measured)",
                "Valid",
                ResolveVerification(latest.EvidenceReference, ecuVerifByAppend),
                latest.RawResponseHex,
                JoinOrDash(dtcsBySignal, "obd.fuel_system_status"),
                JoinOrDash(findingsBySignal, "obd.fuel_system_status"),
                latest.EvidenceReference?.AppendIndex,
                latest.EvidenceReference?.TimestampTicks,
                latest.EvidenceReference?.ClockSegmentId,
                isAnon));
        }

        // 3. Include multi-field Wideband / Narrowband Oxygen & AFR Sensor readings.
        int o2AnonCounter = 0;
        foreach (var group in report.OxygenSensorReadings.GroupBy(o =>
            (HasNamed: !string.IsNullOrWhiteSpace(o.SourceEcu),
             EcuKey: !string.IsNullOrWhiteSpace(o.SourceEcu) ? o.SourceEcu!.Trim() : $"__anon_o2_{o2AnonCounter++}",
             o.ServiceId,
             o.ParameterId,
             o.FrameNumber)))
        {
            ObdOxygenSensorReading[] items = group.ToArray();
            ObdOxygenSensorReading latest = items[^1];
            bool isAnon = !group.Key.HasNamed;
            string ecuDisplay = isAnon ? "(unknown ECU — unmerged)" : group.Key.EcuKey;
            if (!isAnon)
            {
                coveredSignalPids.Add((group.Key.EcuKey, group.Key.ServiceId, group.Key.ParameterId));
            }

            string signalId = $"obd.o2_sensor_0x{latest.ParameterId:X2}";
            string displayName = $"{OxygenKindName(latest.Kind)} (B{latest.ConventionalBank}S{latest.ConventionalSensor})";
            string valSummary = FormatOxygenReadingSummary(latest);
            string unit = latest.Kind == ObdOxygenSensorKind.NarrowbandVoltageAndTrim
                ? "V / %"
                : latest.Kind == ObdOxygenSensorKind.WidebandEquivalenceRatioAndVoltage
                    ? "lambda / V"
                    : "lambda / mA";

            rows.Add(new DiagnosticSensorCatalogRow(
                signalId,
                displayName,
                "Emissions & Oxygen Sensors",
                DiagnosticEntityKind.PhysicalSensor,
                ecuDisplay,
                group.Key.ServiceId,
                group.Key.ParameterId,
                group.Key.FrameNumber,
                FormatServiceContext(group.Key.ServiceId, group.Key.FrameNumber),
                group.Key.FrameNumber.HasValue
                    ? $"S{group.Key.ServiceId:X2} PID 0x{latest.ParameterId:X2} (FF#{group.Key.FrameNumber.Value})"
                    : $"S{group.Key.ServiceId:X2} PID 0x{latest.ParameterId:X2}",
                valSummary,
                FormatRecordedTimestamp(latest.EvidenceReference, clockLookup),
                items.Length,
                OxygenExtreme(items, static v => v[0]),
                OxygenExtreme(items, static v => v[^1]),
                unit,
                DiagnosticSensorAvailabilityState.SupportedDecoded,
                "Supported (Measured)",
                "Valid",
                ResolveVerification(latest.EvidenceReference, ecuVerifByAppend),
                latest.RawResponseHex,
                JoinOrDash(dtcsBySignal, signalId),
                JoinOrDash(findingsBySignal, signalId),
                latest.EvidenceReference?.AppendIndex,
                latest.EvidenceReference?.TimestampTicks,
                latest.EvidenceReference?.ClockSegmentId,
                isAnon));
        }

        AddMisfireAndCalibrationRows(rows, report, clockLookup, ecuVerifByAppend);

        // 3b. Include imported CSV ReportedSample observations grouped by (SignalId, Channel, Unit) so that samples
        // reported in different units or on different channels are never merged into one min/max range (F-DG2).
        // Never fabricating ECU or PID.
        if (!report.ImportedMeasurements.IsDefaultOrEmpty)
        {
            foreach (var group in report.ImportedMeasurements.GroupBy(
                static m => (m.SignalId, Channel: m.Channel ?? string.Empty, Unit: m.Unit ?? string.Empty)))
            {
                ImportedMeasurementObservation[] items = group.ToArray();
                ImportedMeasurementObservation latest = items[^1];
                ImportedMeasurementObservation[] validItems = items
                    .Where(static m => m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true })
                    .ToArray();
                ImportedMeasurementObservation latestWithValue = validItems.Length > 0 ? validItems[^1] : latest;

                string valueDisplay = latestWithValue.Validity == SampleValidity.Valid && latestWithValue.Value is { IsInitialized: true } fp
                    ? FormatFixedPoint(fp)
                    : latestWithValue.Validity == SampleValidity.Missing
                        ? "(missing cell)"
                        : "(invalid)";

                string minDisplay = "-";
                string maxDisplay = "-";
                if (validItems.Length >= 2)
                {
                    FixedPointValue minFp = validItems.Select(static m => m.Value!.Value).OrderBy(ToDouble).First();
                    FixedPointValue maxFp = validItems.Select(static m => m.Value!.Value).OrderBy(ToDouble).Last();
                    minDisplay = FormatFixedPoint(minFp);
                    maxDisplay = FormatFixedPoint(maxFp);
                }
                else if (validItems.Length == 1)
                {
                    minDisplay = FormatFixedPoint(validItems[0].Value!.Value);
                    maxDisplay = minDisplay;
                }

                bool isCsvImport = latestWithValue.AcquisitionMethod == AcquisitionMethod.FileImport;
                string sampleEcuDisplay = isCsvImport ? "(CSV import — no ECU)" : "(Synthetic sample — no ECU)";
                string sampleServiceDisplay = isCsvImport ? "FileImport (CSV)" : $"Sample ({latestWithValue.AcquisitionMethod})";
                string sampleParamDisplay = ImportedParameterDisplay(latest, isCsvImport);
                DiagnosticSensorAvailabilityState availState = latestWithValue.Validity == SampleValidity.Valid
                    ? DiagnosticSensorAvailabilityState.SupportedDecoded
                    : DiagnosticSensorAvailabilityState.Unavailable;
                string availDisplay = isCsvImport
                    ? (availState == DiagnosticSensorAvailabilityState.SupportedDecoded ? "Imported (Measured)" : "Imported (Missing/Invalid)")
                    : (availState == DiagnosticSensorAvailabilityState.SupportedDecoded ? "Synthetic (Measured)" : "Synthetic (Missing/Invalid)");
                string verifDisplay = isCsvImport
                    ? "Unverified (FileImport)"
                    : $"{latestWithValue.Verification} ({latestWithValue.AcquisitionMethod})";

                var syntheticRef = new DiagnosticEvidenceReference(
                    report.SessionId,
                    latestWithValue.AppendIndex,
                    latestWithValue.ClockSegmentId,
                    latestWithValue.TimestampTicks,
                    latestWithValue.SourceSequence,
                    sampleEcuDisplay,
                    string.Empty,
                    IsManualInput: false);

                rows.Add(new DiagnosticSensorCatalogRow(
                    latest.SignalId,
                    FormatSignalName(latest.SignalId),
                    ResolveVehicleSystem(latest.SignalId),
                    DiagnosticEntityKind.DerivedMeasurement,
                    sampleEcuDisplay,
                    0xFE,
                    null,
                    null,
                    sampleServiceDisplay,
                    sampleParamDisplay,
                    valueDisplay,
                    FormatRecordedTimestamp(syntheticRef, clockLookup),
                    items.Length,
                    minDisplay,
                    maxDisplay,
                    latestWithValue.Unit ?? "-",
                    availState,
                    availDisplay,
                    latestWithValue.Validity.ToString(),
                    verifDisplay,
                    "-",
                    JoinOrDash(dtcsBySignal, latest.SignalId),
                    JoinOrDash(findingsBySignal, latest.SignalId),
                    latestWithValue.AppendIndex,
                    latestWithValue.TimestampTicks,
                    latestWithValue.ClockSegmentId));
            }
        }

        // 4. Add declared Supported-but-Not-Measured, Supported-Undecoded, and Unsupported PIDs per discovered ECU/service.
        foreach (ObdCapabilitySummary cap in report.CapabilitySummaries.Where(static c => c.SourceEcu != "(unknown-ecu)"))
        {
            string ecu = cap.SourceEcu;
            foreach (byte pid in cap.SupportedParameters)
            {
                if (ObdCapabilityTracker.IsBitmapParameter(pid) || pid is 0x01 or 0x02)
                {
                    continue;
                }

                if (coveredSignalPids.Contains((ecu, cap.ServiceId, pid)))
                {
                    continue;
                }

                if (ObdPidCatalog.TryGet(pid, out ObdPidDefinition? def) && def is not null)
                {
                    coveredSignalPids.Add((ecu, cap.ServiceId, pid));
                    rows.Add(new DiagnosticSensorCatalogRow(
                        def.SignalId,
                        FormatSignalName(def.SignalId),
                        ResolveVehicleSystem(def.SignalId),
                        def.EntityKind,
                        ecu,
                        cap.ServiceId,
                        pid,
                        null,
                        FormatServiceContext(cap.ServiceId, null),
                        $"S{cap.ServiceId:X2} PID 0x{pid:X2}",
                        "(supported, not measured yet)",
                        "No observations recorded",
                        0,
                        "-",
                        "-",
                        def.Unit,
                        DiagnosticSensorAvailabilityState.SupportedNotMeasured,
                        "Supported (Not Measured)",
                        "NotMeasured",
                        "FromBitmap",
                        cap.RawBitmapHexByRange.TryGetValue((byte)(((pid - 1) / 0x20) * 0x20), out string? hex) ? hex : "-",
                        JoinOrDash(dtcsBySignal, def.SignalId),
                        JoinOrDash(findingsBySignal, def.SignalId),
                        null,
                        null,
                        null));
                }
            }

            foreach (byte pid in cap.SupportedUndecodedParameters)
            {
                if (!coveredSignalPids.Add((ecu, cap.ServiceId, pid)))
                {
                    continue;
                }

                string sig = $"obd.pid_0x{pid:X2}";
                rows.Add(new DiagnosticSensorCatalogRow(
                    sig,
                    $"OBD Service {cap.ServiceId:X2} PID 0x{pid:X2} (Undecoded)",
                    "Emissions & Capability Discovery",
                    DiagnosticEntityKind.EcuCalculatedMeasurement,
                    ecu,
                    cap.ServiceId,
                    pid,
                    null,
                    FormatServiceContext(cap.ServiceId, null),
                    $"S{cap.ServiceId:X2} PID 0x{pid:X2}",
                    "(undecoded)",
                    "Bitmap only",
                    0,
                    "-",
                    "-",
                    "-",
                    DiagnosticSensorAvailabilityState.SupportedUndecoded,
                    "Supported (Undecoded)",
                    "NotDecoded",
                    "FromBitmap",
                    cap.RawBitmapHexByRange.TryGetValue((byte)(((pid - 1) / 0x20) * 0x20), out string? hex) ? hex : "-",
                    "-",
                    "-",
                    null,
                    null,
                    null));
            }

            foreach (byte pid in cap.UnsupportedParameters)
            {
                if (!ObdPidCatalog.TryGet(pid, out ObdPidDefinition? def) || def is null)
                {
                    continue;
                }

                if (!coveredSignalPids.Add((ecu, cap.ServiceId, pid)))
                {
                    continue;
                }

                rows.Add(new DiagnosticSensorCatalogRow(
                    def.SignalId,
                    FormatSignalName(def.SignalId),
                    ResolveVehicleSystem(def.SignalId),
                    def.EntityKind,
                    ecu,
                    cap.ServiceId,
                    pid,
                    null,
                    FormatServiceContext(cap.ServiceId, null),
                    $"S{cap.ServiceId:X2} PID 0x{pid:X2}",
                    "(unsupported)",
                    "Bitmap declared unsupported",
                    0,
                    "-",
                    "-",
                    def.Unit,
                    DiagnosticSensorAvailabilityState.Unsupported,
                    "Unsupported",
                    "NotSupported",
                    "FromBitmap",
                    cap.RawBitmapHexByRange.TryGetValue((byte)(((pid - 1) / 0x20) * 0x20), out string? hex) ? hex : "-",
                    JoinOrDash(dtcsBySignal, def.SignalId),
                    JoinOrDash(findingsBySignal, def.SignalId),
                    null,
                    null,
                    null));
            }
        }

        // 5. Remaining catalog definitions never seen in bitmaps or responses -> Unknown (Not Assessed).
        var observedSignalIds = rows.Select(static r => r.SignalId).ToHashSet(StringComparer.Ordinal);
        foreach (ObdPidDefinition def in ObdPidCatalog.All.OrderBy(static d => d.ParameterId))
        {
            if (observedSignalIds.Contains(def.SignalId))
            {
                continue;
            }

            rows.Add(new DiagnosticSensorCatalogRow(
                def.SignalId,
                FormatSignalName(def.SignalId),
                ResolveVehicleSystem(def.SignalId),
                def.EntityKind,
                "(not queried)",
                0x01,
                def.ParameterId,
                null,
                "Unqueried (S01)",
                $"S01 PID 0x{def.ParameterId:X2}",
                "(not assessed)",
                "-",
                0,
                "-",
                "-",
                def.Unit,
                DiagnosticSensorAvailabilityState.Unknown,
                "Unknown (Not Assessed)",
                "NotAssessed",
                "Unknown",
                "-",
                JoinOrDash(dtcsBySignal, def.SignalId),
                JoinOrDash(findingsBySignal, def.SignalId),
                null,
                null,
                null));
        }

        // 6. Explicit Enhanced & External boundaries.
        rows.Add(new DiagnosticSensorCatalogRow(
            "ext.oem_enhanced_did",
            "OEM Enhanced Actuator / VVT / Cylinder Misfire DIDs",
            "Enhanced & Manufacturer Specific",
            DiagnosticEntityKind.EcuState,
            "Vehicle ECU (OEM)",
            0x22,
            null,
            null,
            "Enhanced UDS",
            "UDS 0x22 / OEM DID",
            "(requires verified OEM profile)",
            "-",
            0,
            "-",
            "-",
            "-",
            DiagnosticSensorAvailabilityState.EnhancedRequired,
            "Requires Enhanced Diagnostics",
            "Unverified",
            "Unknown",
            "-",
            "-",
            "-",
            null,
            null,
            null));

        rows.Add(new DiagnosticSensorCatalogRow(
            "ext.mechanical_and_scope",
            "External Fuel Pressure Gauge / Multimeter / Oscilloscope",
            "External Instruments",
            DiagnosticEntityKind.ExternalInstrumentMeasurement,
            "External Test Equipment",
            0x00,
            null,
            null,
            "Manual / Scope",
            "External Instrument",
            "(not measured)",
            "-",
            0,
            "-",
            "-",
            "-",
            DiagnosticSensorAvailabilityState.ExternalMeasurementRequired,
            "Requires External Measurement",
            "NotAssessed",
            "Unknown",
            "-",
            "-",
            "-",
            null,
            null,
            null));

        return rows.ToImmutable();
    }

    internal const string MonitorStatusName = "Warning Lamp And Readiness (PID 01)";
    internal const string FuelSystemStatusName = "Fuel System Status (PID 03)";
    private const string UnreadableReadiness = "(unreadable readiness bytes)";

    public static ImmutableArray<DiagnosticSensorHistoryItem> BuildHistory(
        DiagnosticInvestigationReport report,
        DiagnosticSensorCatalogRow? row)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (row is null)
        {
            return [];
        }

        Dictionary<int, ClockSegment> clockLookup = BuildClockLookup(report);
        Dictionary<long, ProvenanceVerification> verifLookup = BuildVerificationLookup(report);
        var items = ImmutableArray.CreateBuilder<DiagnosticSensorHistoryItem>();

        if (row.ServiceId == 0xFE && !report.ImportedMeasurements.IsDefaultOrEmpty)
        {
            foreach (ImportedMeasurementObservation imp in report.ImportedMeasurements.Where(m => MatchesImportedRow(m, row)))
            {
                bool isCsv = imp.AcquisitionMethod == AcquisitionMethod.FileImport;
                string sampleEcu = isCsv ? "(CSV import — no ECU)" : "(Synthetic sample — no ECU)";
                var evRef = new DiagnosticEvidenceReference(
                    report.SessionId,
                    imp.AppendIndex,
                    imp.ClockSegmentId,
                    imp.TimestampTicks,
                    imp.SourceSequence,
                    sampleEcu,
                    string.Empty,
                    IsManualInput: false);
                string val = imp.Validity == SampleValidity.Valid && imp.Value is { IsInitialized: true } fp
                    ? FormatFixedPoint(fp)
                    : imp.Validity == SampleValidity.Missing
                        ? "(missing)"
                        : "(invalid)";
                items.Add(new DiagnosticSensorHistoryItem(
                    imp.AppendIndex,
                    imp.ClockSegmentId,
                    FormatRelativeSeconds(evRef, clockLookup),
                    imp.TimestampTicks,
                    val,
                    imp.Unit ?? "-",
                    imp.Validity.ToString(),
                    isCsv ? "FileImport (Unverified)" : $"{imp.AcquisitionMethod} ({imp.Verification})",
                    "(ReportedSample — no ECU raw bytes)",
                    isCsv ? "Unverified (FileImport)" : $"{imp.Verification} ({imp.AcquisitionMethod})",
                    imp.Validity == SampleValidity.Valid ? string.Empty : $"Sample cell reported as {imp.Validity}"));
            }

            return items.ToImmutable();
        }

        if (row.SignalId == "obd.fuel_system_status")
        {
            foreach (ObdFuelSystemStatus f in report.FuelSystemStatuses)
            {
                if (!MatchesEcuAndService(f.SourceEcu, f.ServiceId, f.FrameNumber, row))
                {
                    continue;
                }

                string val = DescribeFuelSystem(f);
                items.Add(new DiagnosticSensorHistoryItem(
                    f.EvidenceReference?.AppendIndex,
                    f.EvidenceReference?.ClockSegmentId,
                    FormatRelativeSeconds(f.EvidenceReference, clockLookup),
                    f.EvidenceReference?.TimestampTicks,
                    val,
                    "state",
                    "Valid",
                    "PositiveResponse",
                    f.RawResponseHex,
                    ResolveVerification(f.EvidenceReference, verifLookup),
                    string.Empty));
            }

            return items.ToImmutable();
        }

        if (row.SignalId == "obd.monitor_status" && !report.MonitorStatuses.IsDefaultOrEmpty)
        {
            foreach (ObdMonitorStatus status in report.MonitorStatuses)
            {
                bool sameRow = row.IsAnonymousEcu
                    ? string.IsNullOrWhiteSpace(status.SourceEcu) && status.EvidenceReference?.AppendIndex == row.LatestAppendIndex
                    : status.SourceEcu?.Trim() == row.SourceEcu;
                if (!sameRow)
                {
                    continue;
                }

                bool readable = ObdStatusText.TryDescribe(0x01, status.RawStatusBytes.AsSpan(), out string? statusWords);
                items.Add(new DiagnosticSensorHistoryItem(
                    status.EvidenceReference?.AppendIndex,
                    status.EvidenceReference?.ClockSegmentId,
                    FormatRelativeSeconds(status.EvidenceReference, clockLookup),
                    status.EvidenceReference?.TimestampTicks,
                    statusWords ?? UnreadableReadiness,
                    "state",
                    readable ? "Valid" : "Invalid",
                    "PositiveResponse",
                    status.RawResponseHex,
                    ResolveVerification(status.EvidenceReference, verifLookup),
                    string.Empty));
            }

            return items.ToImmutable();
        }

        if (row.SignalId.StartsWith("obd.o2_sensor_0x", StringComparison.Ordinal))
        {
            foreach (ObdOxygenSensorReading o in report.OxygenSensorReadings)
            {
                if (o.ParameterId != row.ParameterId || !MatchesEcuAndService(o.SourceEcu, o.ServiceId, o.FrameNumber, row))
                {
                    continue;
                }

                items.Add(new DiagnosticSensorHistoryItem(
                    o.EvidenceReference?.AppendIndex,
                    o.EvidenceReference?.ClockSegmentId,
                    FormatRelativeSeconds(o.EvidenceReference, clockLookup),
                    o.EvidenceReference?.TimestampTicks,
                    FormatOxygenReadingSummary(o),
                    row.Unit,
                    "Valid",
                    "PositiveResponse",
                    o.RawResponseHex,
                    ResolveVerification(o.EvidenceReference, verifLookup),
                    string.Empty));
            }

            return items.ToImmutable();
        }

        foreach (DecodedDiagnosticMeasurement m in report.DecodedMeasurements)
        {
            if (!string.Equals(m.SignalId, row.SignalId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!MatchesEcuAndService(m.SourceEcu, m.ServiceId, m.FrameNumber, row))
            {
                continue;
            }

            string? stateWords = m.Value is null ? DescribeState(m) : null;
            string val = stateWords ?? (m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true } fp
                ? FormatFixedPoint(fp)
                : m.Availability == CapabilityAvailability.Unsupported
                    ? "(unsupported)"
                    : m.Validity == SampleValidity.Missing
                        ? "(unavailable)"
                        : "(invalid)");

            items.Add(new DiagnosticSensorHistoryItem(
                m.EvidenceReference?.AppendIndex,
                m.EvidenceReference?.ClockSegmentId,
                FormatRelativeSeconds(m.EvidenceReference, clockLookup),
                m.EvidenceReference?.TimestampTicks,
                val,
                m.Unit ?? (stateWords is null ? "-" : "state"),
                stateWords is null ? m.Validity.ToString() : "Valid",
                m.QueryOutcome.ToString(),
                string.IsNullOrWhiteSpace(m.RawResponseHex) ? "-" : m.RawResponseHex,
                ResolveVerification(m.EvidenceReference, verifLookup),
                stateWords is null ? m.FailureReason ?? string.Empty : string.Empty));
        }

        return items.ToImmutable();
    }

    public static string ResolveVehicleSystem(string signalId)
    {
        ArgumentNullException.ThrowIfNull(signalId);
        return CarKnowledge.General.Sensor(signalId)?.Group
            ?? (signalId.StartsWith("uds.", StringComparison.Ordinal) || signalId.StartsWith("synthetic.", StringComparison.Ordinal)
                ? "Enhanced & Manufacturer Specific"
                : "General OBD / Other");
    }

    public static string FormatSignalName(string signalId)
    {
        if (string.IsNullOrWhiteSpace(signalId))
        {
            return "Unknown Signal";
        }

        if (CarKnowledge.General.Sensor(signalId) is { } known)
        {
            return known.Name;
        }

        string trimmed = signalId;
        if (trimmed.StartsWith("obd.", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }
        else if (trimmed.StartsWith("uds.", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }
        else if (trimmed.StartsWith("imported.", StringComparison.Ordinal))
        {
            trimmed = trimmed[9..];
        }
        else if (trimmed.StartsWith("synthetic.", StringComparison.Ordinal))
        {
            trimmed = trimmed[10..];
        }
        string[] parts = trimmed.Split('_', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i];
            parts[i] = char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..] : string.Empty);
        }

        return string.Join(' ', parts);
    }

    public static string FormatFixedPoint(FixedPointValue value)
    {
        if (!value.IsInitialized)
        {
            return "-";
        }

        decimal scaled = value.Mantissa;
        if (value.ScaleExponent > 0)
        {
            for (int i = 0; i < value.ScaleExponent; i++)
            {
                scaled *= 10m;
            }
        }
        else if (value.ScaleExponent < 0)
        {
            for (int i = 0; i < -value.ScaleExponent; i++)
            {
                scaled /= 10m;
            }
        }

        return scaled.ToString("0.#####", CultureInfo.InvariantCulture);
    }

    private static string ImportedParameterDisplay(ImportedMeasurementObservation m, bool isCsvImport) =>
        isCsvImport
            ? (m.SignalId.StartsWith("imported.", StringComparison.Ordinal) ? "Unmapped CSV" : "Mapped CSV")
            : (string.IsNullOrWhiteSpace(m.Channel) ? "Synthetic Sample" : m.Channel);

    /// <summary>
    /// True when an imported/sample observation belongs to a catalog row built by <see cref="Build"/>:
    /// same SignalId, same unit and the same channel-derived parameter display. Rows only expose the display forms
    /// of Unit/Channel, so the comparison uses the same display mapping the builder used.
    /// </summary>
    internal static bool MatchesImportedRow(ImportedMeasurementObservation m, DiagnosticSensorCatalogRow row) =>
        string.Equals(m.SignalId, row.SignalId, StringComparison.Ordinal)
        && string.Equals(m.Unit ?? "-", row.Unit, StringComparison.Ordinal)
        && string.Equals(
            ImportedParameterDisplay(m, m.AcquisitionMethod == AcquisitionMethod.FileImport),
            row.ParameterDisplay,
            StringComparison.Ordinal);

    public static double ToDouble(FixedPointValue value) =>
        value.IsInitialized ? value.Mantissa * Math.Pow(10.0, value.ScaleExponent) : 0.0;

    internal static Dictionary<int, ClockSegment> BuildClockLookup(DiagnosticInvestigationReport report)
    {
        var dict = new Dictionary<int, ClockSegment>();
        if (!report.ClockSegments.IsDefaultOrEmpty)
        {
            foreach (ClockSegment seg in report.ClockSegments)
            {
                dict[seg.SegmentId] = seg;
            }
        }

        return dict;
    }

    internal static Dictionary<long, ProvenanceVerification> BuildVerificationLookup(DiagnosticInvestigationReport report)
    {
        var dict = new Dictionary<long, ProvenanceVerification>();
        foreach (DiagnosticResponseEnvelope env in report.ObservedRawResponses)
        {
            if (env.EvidenceReference?.AppendIndex is long idx)
            {
                dict[idx] = env.EcuVerification;
            }
        }

        return dict;
    }

    internal static string FormatRelativeSeconds(DiagnosticEvidenceReference? evRef, Dictionary<int, ClockSegment> clockLookup)
    {
        if (evRef?.ClockSegmentId is not int segId || evRef.TimestampTicks is not long ticks)
        {
            return "-";
        }

        if (clockLookup.TryGetValue(segId, out ClockSegment? seg))
        {
            if (string.Equals(seg.ClockKind, "import-no-time", StringComparison.Ordinal))
            {
                return string.Create(CultureInfo.InvariantCulture, $"row #{ticks} (no clock)");
            }

            if (seg.TickFrequencyHz > 0)
            {
                double sec = ticks / (double)seg.TickFrequencyHz;
                return string.Create(CultureInfo.InvariantCulture, $"{sec:0.###} s");
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"t={ticks}");
    }

    private static string FormatRecordedTimestamp(DiagnosticEvidenceReference? evRef, Dictionary<int, ClockSegment> clockLookup)
    {
        if (evRef is null)
        {
            return "Fixture (unrecorded time)";
        }

        if (evRef.ClockSegmentId is not int segId || evRef.TimestampTicks is not long ticks)
        {
            return "Recorded (no clock ticks)";
        }

        if (clockLookup.TryGetValue(segId, out ClockSegment? seg))
        {
            if (string.Equals(seg.ClockKind, "import-no-time", StringComparison.Ordinal))
            {
                return string.Create(CultureInfo.InvariantCulture, $"CSV row #{ticks} (no timestamps)");
            }

            if (seg.TickFrequencyHz > 0)
            {
                double sec = ticks / (double)seg.TickFrequencyHz;
                string tzNote = string.Equals(seg.ClockKind, "import-wall-clock-unspecified-tz", StringComparison.Ordinal)
                    ? "wall-clock, tz unspec."
                    : "recorded";
                return string.Create(CultureInfo.InvariantCulture, $"Seg {segId} @ {sec:0.###} s ({tzNote})");
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"Seg {segId} @ ticks={ticks} (recorded)");
    }

    private static string FormatServiceContext(byte serviceId, byte? frameNumber) =>
        serviceId == 0x22
            ? "Enhanced UDS (0x22)"
            : serviceId == 0x02 && frameNumber.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"Freeze-Frame #{frameNumber.Value} (S02)")
                : string.Create(CultureInfo.InvariantCulture, $"Recorded (S{serviceId:X2})");

    private static string ResolveVerification(DiagnosticEvidenceReference? evRef, Dictionary<long, ProvenanceVerification> lookup)
    {
        if (evRef?.AppendIndex is long idx && lookup.TryGetValue(idx, out ProvenanceVerification verif))
        {
            return verif.ToString();
        }

        return "Unknown";
    }

    internal static string OxygenKindName(ObdOxygenSensorKind kind) => kind switch
    {
        ObdOxygenSensorKind.WidebandEquivalenceRatioAndVoltage => "Wideband A/F (λ / V)",
        ObdOxygenSensorKind.WidebandEquivalenceRatioAndCurrent => "Wideband A/F (λ / mA)",
        _ => "Narrowband O2",
    };

    // The two numbers of a sensor, each at its own lowest or highest, in the order of the unit ("V / %", "lambda / V").
    private static string OxygenExtreme(ObdOxygenSensorReading[] readings, Func<FixedPointValue[], FixedPointValue> pick)
    {
        string Of(Func<ObdOxygenSensorReading, FixedPointValue?> part)
        {
            FixedPointValue[] values = [.. readings.Select(part).OfType<FixedPointValue>().OrderBy(ToDouble)];
            return values.Length == 0 ? "-" : FormatFixedPoint(pick(values));
        }

        return readings[^1].Kind switch
        {
            ObdOxygenSensorKind.NarrowbandVoltageAndTrim =>
                $"{Of(static r => r.VoltageVolts)} / {Of(static r => r.TrimUsedInCalculation == true ? r.ShortTermFuelTrimPercent : null)}",
            ObdOxygenSensorKind.WidebandEquivalenceRatioAndVoltage => $"{Of(static r => r.EquivalenceRatioLambda)} / {Of(static r => r.VoltageVolts)}",
            _ => $"{Of(static r => r.EquivalenceRatioLambda)} / {Of(static r => r.CurrentMilliAmps)}",
        };
    }

    private static string FormatOxygenReadingSummary(ObdOxygenSensorReading r)
    {
        return r.Kind switch
        {
            ObdOxygenSensorKind.NarrowbandVoltageAndTrim => r.TrimUsedInCalculation == true && r.ShortTermFuelTrimPercent is { IsInitialized: true } stft
                ? $"{FormatFixedPoint(r.VoltageVolts!.Value)} V | STFT {FormatFixedPoint(stft)} %"
                : $"{FormatFixedPoint(r.VoltageVolts!.Value)} V | STFT (not used)",
            ObdOxygenSensorKind.WidebandEquivalenceRatioAndVoltage =>
                $"lambda={FormatFixedPoint(r.EquivalenceRatioLambda!.Value)} | {FormatFixedPoint(r.VoltageVolts!.Value)} V",
            ObdOxygenSensorKind.WidebandEquivalenceRatioAndCurrent =>
                $"lambda={FormatFixedPoint(r.EquivalenceRatioLambda!.Value)} | {FormatFixedPoint(r.CurrentMilliAmps!.Value)} mA",
            _ => r.RawResponseHex,
        };
    }

    private static bool MatchesEcuAndService(string? sourceEcu, byte serviceId, byte? frameNumber, DiagnosticSensorCatalogRow row)
    {
        if (row.ServiceId != serviceId || row.FrameNumber != frameNumber)
        {
            return false;
        }

        if (row.IsAnonymousEcu)
        {
            return string.IsNullOrWhiteSpace(sourceEcu) && row.LatestAppendIndex.HasValue
                ? true
                : string.IsNullOrWhiteSpace(sourceEcu);
        }

        return string.Equals(sourceEcu?.Trim() ?? string.Empty, row.SourceEcu, StringComparison.Ordinal);
    }

    private static DiagnosticSensorAvailabilityState MapMeasurementAvailability(DecodedDiagnosticMeasurement m)
    {
        if (m.Availability == CapabilityAvailability.Unsupported || m.QueryOutcome == DiagnosticQueryOutcome.UnsupportedOperation)
        {
            return DiagnosticSensorAvailabilityState.Unsupported;
        }

        if (m.QueryOutcome is DiagnosticQueryOutcome.NoResponse or DiagnosticQueryOutcome.Timeout or DiagnosticQueryOutcome.RequestNotAttempted or DiagnosticQueryOutcome.NegativeResponse)
        {
            return DiagnosticSensorAvailabilityState.Unavailable;
        }

        if (m.Validity == SampleValidity.Valid && m.Value is not null)
        {
            return DiagnosticSensorAvailabilityState.SupportedDecoded;
        }

        if (m.Availability == CapabilityAvailability.Supported)
        {
            return m.FailureReason?.Contains("Unsupported", StringComparison.OrdinalIgnoreCase) == true
                ? DiagnosticSensorAvailabilityState.SupportedUndecoded
                : DiagnosticSensorAvailabilityState.Unavailable;
        }

        return DiagnosticSensorAvailabilityState.Unknown;
    }

    private static string FormatAvailability(DiagnosticSensorAvailabilityState state) => state switch
    {
        DiagnosticSensorAvailabilityState.SupportedDecoded => "Supported (Measured)",
        DiagnosticSensorAvailabilityState.SupportedNotMeasured => "Supported (Not Measured)",
        DiagnosticSensorAvailabilityState.SupportedUndecoded => "Supported (Undecoded)",
        DiagnosticSensorAvailabilityState.Unsupported => "Unsupported",
        DiagnosticSensorAvailabilityState.Unavailable => "Unavailable",
        DiagnosticSensorAvailabilityState.EnhancedRequired => "Requires Enhanced Diagnostics",
        DiagnosticSensorAvailabilityState.ExternalMeasurementRequired => "Requires External Measurement",
        _ => "Unknown",
    };

    private static Dictionary<string, List<string>> BuildDtcLookup(DiagnosticInvestigationReport report)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (DiagnosticKnowledgeEntry entry in report.DtcKnowledgeMatches)
        {
            foreach (string signal in entry.RelatedSignals)
            {
                if (!map.TryGetValue(signal, out List<string>? list))
                {
                    list = [];
                    map[signal] = list;
                }

                if (!list.Contains(entry.Code, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(entry.Code);
                }
            }
        }

        return map;
    }

    private static Dictionary<string, List<string>> BuildFindingLookup(DiagnosticInvestigationReport report)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (DiagnosticAnomalyFinding finding in report.CalculatedFindings)
        {
            var matchedSignals = new HashSet<string>(StringComparer.Ordinal);
            foreach (ObdPidDefinition def in ObdPidCatalog.All)
            {
                if (finding.Summary.Contains(def.SignalId, StringComparison.Ordinal)
                    || finding.SupportingEvidence.Any(e => e.Contains(def.SignalId, StringComparison.Ordinal)))
                {
                    matchedSignals.Add(def.SignalId);
                }
            }

            // Upper case stands in for a comparison that ignores case, so that a set can answer it at once.
            var evidence = finding.EvidenceReferences
                .Select(static r => (r.RawHex.ToUpperInvariant(), (r.SourceEcu ?? string.Empty).ToUpperInvariant()))
                .ToHashSet();
            foreach (DecodedDiagnosticMeasurement m in report.DecodedMeasurements)
            {
                if (evidence.Contains((m.RawResponseHex.ToUpperInvariant(), (m.SourceEcu ?? string.Empty).ToUpperInvariant())))
                {
                    matchedSignals.Add(m.SignalId);
                }
            }

            foreach (string signal in matchedSignals)
            {
                if (!map.TryGetValue(signal, out List<string>? list))
                {
                    list = [];
                    map[signal] = list;
                }

                if (!list.Contains(finding.RuleId, StringComparer.Ordinal))
                {
                    list.Add($"{finding.RuleId}: {finding.Title}");
                }
            }
        }

        return map;
    }

    /// <summary>
    /// Misfire monitor results (Service 06, monitors A1-AD; cylinder n is A1 + n) and calibration identifiers (Service 09 04).
    /// </summary>
    private static void AddMisfireAndCalibrationRows(
        ImmutableArray<DiagnosticSensorCatalogRow>.Builder rows,
        DiagnosticInvestigationReport report,
        Dictionary<int, ClockSegment> clockLookup,
        Dictionary<long, ProvenanceVerification> verificationLookup)
    {
        void Add(string signalId, string name, string system, string? ecu, byte service, byte parameter, string parameterLabel,
            string value, int samples, string unit, string rawHex, DiagnosticEvidenceReference? evidence) =>
            rows.Add(new DiagnosticSensorCatalogRow(
                signalId, name, system, DiagnosticEntityKind.EcuCalculatedMeasurement,
                string.IsNullOrWhiteSpace(ecu) ? "(unknown ECU — unmerged)" : ecu, service, parameter, null,
                FormatServiceContext(service, null), parameterLabel, value,
                FormatRecordedTimestamp(evidence, clockLookup), samples, "-", "-", unit,
                DiagnosticSensorAvailabilityState.SupportedDecoded, "Supported (Measured)", "Valid",
                ResolveVerification(evidence, verificationLookup), rawHex, "-", "-",
                evidence?.AppendIndex, evidence?.TimestampTicks, evidence?.ClockSegmentId,
                string.IsNullOrWhiteSpace(ecu)));

        if (!report.MonitorTestResults.IsDefaultOrEmpty)
        {
            foreach (var group in report.MonitorTestResults
                .Where(static r => ObdSelfTestText.MisfireName(r) is not null)
                .GroupBy(static r => (r.SourceEcu, r.MonitorId, r.TestId)))
            {
                ObdMonitorTestResult latest = group.Last();
                Add($"obd.misfire_{latest.MonitorId:X2}_{latest.TestId:X2}", ObdSelfTestText.MisfireName(latest)!, "Ignition & Misfire",
                    latest.SourceEcu, 0x06, latest.MonitorId, $"S06 MID 0x{latest.MonitorId:X2} TID 0x{latest.TestId:X2}",
                    latest.RawTestValue.ToString(System.Globalization.CultureInfo.InvariantCulture), group.Count(),
                    // Unit 0x24 is a plain count. Anything else is shown unscaled and labelled so.
                    latest.UnitAndScalingId == 0x24 ? "count" : $"raw (unit 0x{latest.UnitAndScalingId:X2})",
                    latest.RawResponseHex, latest.EvidenceReference);
            }
        }

        // Every other self-test, with its unit and limits where known.
        if (!report.MonitorTestResults.IsDefaultOrEmpty)
        {
            foreach (var group in report.MonitorTestResults
                .Where(static r => ObdSelfTestText.MisfireName(r) is null)
                .GroupBy(static r => (r.SourceEcu, r.MonitorId, r.TestId)))
            {
                ObdMonitorTestResult latest = group.Last();
                Add($"obd.selftest_{latest.MonitorId:X2}_{latest.TestId:X2}",
                    ObdSelfTestText.Name(latest), "Self-test results",
                    latest.SourceEcu, 0x06, latest.MonitorId, $"S06 MID 0x{latest.MonitorId:X2} TID 0x{latest.TestId:X2}",
                    ObdSelfTestText.Describe(latest), group.Count(), "-", latest.RawResponseHex, latest.EvidenceReference);
            }
        }

        if (!report.CalibrationIds.IsDefaultOrEmpty)
        {
            foreach (var group in report.CalibrationIds.GroupBy(static c => (c.SourceEcu, c.Part, c.Value)))
            {
                ObdCalibrationId latest = group.Last();
                (string signal, string name) = latest.Part switch
                {
                    0x06 => ("obd.calibration_number", "Software calibration check number"),
                    0x0A => ("obd.module_name", "Module name"),
                    _ => ("obd.calibration_id", "Software calibration identifier"),
                };
                Add($"{signal}.{latest.Value}", name, "Module identity",
                    latest.SourceEcu, 0x09, latest.Part, $"S09 PID 0x{latest.Part:X2}", latest.Value, group.Count(), "-", "-", latest.EvidenceReference);
            }
        }
    }

    private static string JoinOrDash(Dictionary<string, List<string>> map, string key) =>
        map.TryGetValue(key, out List<string>? values) && values.Count > 0 ? string.Join("; ", values) : "-";
}
