using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>Everything of one recording that can be shown on a part. A freeze frame is a stored moment and is not a reading here.</summary>
internal sealed class SchematicEvidence
{
    private readonly ILookup<string, SchematicReading> _readings;

    public SchematicEvidence(DiagnosticInvestigationReport report, BaselineComparisonResult? baseline)
    {
        _readings = Readings(report).ToLookup(static r => r.SignalId, StringComparer.Ordinal);
        Monitors = report.MonitorTestResults.IsDefaultOrEmpty ? [] : report.MonitorTestResults;
        ParsedDiagnosticTroubleCode[] all = report.ReportedDtcs.IsDefaultOrEmpty ? [] : [.. report.ReportedDtcs];
        Codes = [.. all.Where(static c => c.StatusCategory != DtcStatusCategory.ManualEntry)];
        TypedCodes = [.. all.Where(static c => c.StatusCategory == DtcStatusCategory.ManualEntry)];
        Findings = report.ProductionRules?.Findings ?? [];
        Drifted = [.. (baseline?.Comparisons ?? []).Where(static c => c.Assessment == DriftAssessment.OutsideBaselineBand)];
        OxygenSensors = report.OxygenSensorReadings.IsDefaultOrEmpty ? [] : report.OxygenSensorReadings;
    }

    public ImmutableArray<ObdMonitorTestResult> Monitors { get; }

    /// <summary>Codes the car reported.</summary>
    public ImmutableArray<ParsedDiagnosticTroubleCode> Codes { get; }

    /// <summary>Codes a person typed in. They are shown, and they are not evidence about the car.</summary>
    public ImmutableArray<ParsedDiagnosticTroubleCode> TypedCodes { get; }

    public ImmutableArray<ProductionDiagnosticFinding> Findings { get; }

    public ImmutableArray<SignalDriftResult> Drifted { get; }

    public ImmutableArray<ObdOxygenSensorReading> OxygenSensors { get; }

    /// <summary>Oldest first.</summary>
    public IEnumerable<SchematicReading> Of(IEnumerable<string> signals) => signals.SelectMany(s => _readings[s]).OrderBy(static r => r.Order);

    private static IEnumerable<SchematicReading> Readings(DiagnosticInvestigationReport report)
    {
        long order = 0;
        foreach (DecodedDiagnosticMeasurement m in report.DecodedMeasurements.IsDefaultOrEmpty ? [] : report.DecodedMeasurements)
        {
            if (m.ServiceId != 0x02)
            {
                yield return new(m.SignalId, m.SourceEcu, m.Validity == SampleValidity.Valid ? Number(m.Value) : null, m.Unit,
                    order++, m.EvidenceReference?.AppendIndex);
            }
        }

        // A question that got no answer has no decoded value. It is still something that was asked.
        foreach (DiagnosticResponseEnvelope reply in report.ObservedRawResponses.IsDefaultOrEmpty ? [] : report.ObservedRawResponses)
        {
            if (reply is { PayloadKind: not ObdRawPayloadKind.CompleteApplicationPayload, ServiceId: 0x01, ExpectedParameterId: { } pid }
                && ObdPidCatalog.TryGet(pid, out ObdPidDefinition? asked))
            {
                yield return new(asked!.SignalId, reply.SourceEcu, null, asked.Unit, order++, reply.EvidenceReference?.AppendIndex);
            }
        }

        foreach (ImportedMeasurementObservation m in report.ImportedMeasurements.IsDefaultOrEmpty ? [] : report.ImportedMeasurements)
        {
            yield return new(m.SignalId, m.Channel, m.Validity == SampleValidity.Valid ? Number(m.Value) : null, m.Unit, order++, m.AppendIndex);
        }

        foreach (Derived.AdapterVoltageReading v in report.AdapterVoltages.IsDefaultOrEmpty ? [] : report.AdapterVoltages)
        {
            yield return new("at.read_voltage", null, Number(v.Volts), "V", order++, v.EvidenceReference.AppendIndex);
        }

        foreach (Derived.DerivedSignalSample s in report.DerivedSignals?.Samples ?? [])
        {
            if (s.Value is { } value)
            {
                yield return new(s.SignalId, s.SourceEcu, value, s.Unit, order++, null);
            }
        }
    }

    private static decimal? Number(FixedPointValue? value)
    {
        if (value is not { IsInitialized: true } fixedPoint)
        {
            return null;
        }

        decimal number = fixedPoint.Mantissa;
        for (int i = 0; i < Math.Abs((int)fixedPoint.ScaleExponent); i++)
        {
            number = fixedPoint.ScaleExponent < 0 ? number / 10m : number * 10m;
        }

        return number;
    }
}
