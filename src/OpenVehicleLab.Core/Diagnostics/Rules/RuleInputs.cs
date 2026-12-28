using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>Sorts a report into one scope for each named ECU and clock. What cannot be placed is left out and the reason is kept.</summary>
internal sealed class RuleInputs
{
    private readonly DerivedSignalInputs _live;
    private readonly Dictionary<(string Ecu, int Segment), RuleScope> _scopes = [];
    private readonly Dictionary<string, string> _rejected = new(StringComparer.Ordinal);

    public RuleInputs(DiagnosticInvestigationReport report)
    {
        Report = report;
        _live = new DerivedSignalInputs(report, default);
        foreach (DerivedSignalScope live in _live.Scopes)
        {
            _scopes[(live.Ecu, live.SegmentId)] = new RuleScope(live);
        }

        foreach (DerivedSignalSample sample in report.DerivedSignals is { } derived ? derived.Samples : [])
        {
            if (sample is { SourceEcu: { } ecu, ClockSegmentId: { } segment } && _scopes.TryGetValue((ecu, segment), out RuleScope? scope))
            {
                scope.Derived.Add(sample);
            }
        }

        foreach (ObdMonitorTestResult result in OrEmpty(report.MonitorTestResults))
        {
            Place(ProductionRuleCatalog.SelfTests, result.SourceEcu, result.EvidenceReference)?.SelfTests.Add(result);
        }

        foreach (ObdMonitorStatus status in OrEmpty(report.MonitorStatuses))
        {
            Place(ProductionRuleCatalog.LampStatus, status.SourceEcu, status.EvidenceReference)?.LampStatuses.Add(status);
        }

        foreach (ObdCapabilityConflict conflict in OrEmpty(report.CapabilityConflicts))
        {
            // The support list and the reply must share a clock too.
            if (conflict.ServiceId == 0x01 && conflict.BitmapEvidence?.ClockSegmentId == conflict.ContradictingEvidence?.ClockSegmentId)
            {
                Place(ProductionRuleCatalog.SupportList, conflict.SourceEcu, conflict.ContradictingEvidence)?.SupportConflicts.Add(conflict);
            }
        }

        foreach (DecodedDiagnosticMeasurement reading in report.DecodedMeasurements)
        {
            if (reading is { ServiceId: 0x02, FrameNumber: { } frame, Validity: SampleValidity.Valid, Value: not null })
            {
                Place(ProductionRuleCatalog.FreezeFrame, reading.SourceEcu, reading.EvidenceReference)?.FreezeReadings.Add((frame, reading));
            }
            else if (reading is { ServiceId: 0x01, ParameterId: 0x4F or 0x50, ServiceReplyHex.Length: 12 })
            {
                Place(ProductionRuleCatalog.SupportList, reading.SourceEcu, reading.EvidenceReference)?
                    .ScaleReplies.Add((reading.ParameterId, OfflineDiagnosticInvestigator.SetsOwnScale(reading), reading.EvidenceReference!));
            }
        }

        foreach (DiagnosticResponseEnvelope reply in report.ObservedRawResponses)
        {
            AddRawReply(reply);
        }

        Scopes = [.. _scopes.Values.OrderBy(static s => s.Ecu, StringComparer.Ordinal).ThenBy(static s => s.SegmentId)];
    }

    public DiagnosticInvestigationReport Report { get; }

    public ImmutableArray<RuleScope> Scopes { get; }

    public bool TryGetClock(int segmentId, out Time.ClockSegment? clock) => _live.TryGetClock(segmentId, out clock);

    /// <summary>Why no ECU has any of these inputs.</summary>
    public string DescribeAbsent(DiagnosticRuleMetadata rule)
    {
        string[] own = [.. rule.RequiredSignals.Where(_rejected.ContainsKey).Select(id => $"{id} {_rejected[id]}")];
        if (own.Length > 0)
        {
            return string.Join("; ", own);
        }

        // A calculated value says itself what it was missing.
        string[] derived = [.. (Report.DerivedSignals is { } all ? all.Samples : [])
            .Where(s => !s.IsAssessed && s.SourceEcu is null && rule.RequiredSignals.Contains(s.SignalId))
            .Select(static s => $"{s.SignalId}: {s.NotAssessedReason}")];
        ImmutableArray<string> plain = [.. rule.RequiredSignals.Where(id => !derived.Any(d => d.StartsWith(id, StringComparison.Ordinal)))];
        return string.Join("; ", derived.Append(plain.IsEmpty ? "" : _live.DescribeAbsent(plain)).Where(static s => s.Length > 0));
    }

    private static ImmutableArray<T> OrEmpty<T>(ImmutableArray<T> items) => items.IsDefault ? [] : items;

    private void AddRawReply(DiagnosticResponseEnvelope reply)
    {
        if (reply.PayloadKind != ObdRawPayloadKind.CompleteApplicationPayload
            || reply.ServiceId is not (0x01 or 0x03 or 0x22)
            || !OfflineDiagnosticInvestigator.TryDecodeHex(reply.RawHex, out byte[] bytes, out _))
        {
            return;
        }

        if (reply.ServiceId == 0x22)
        {
            if (!ObdOnUds.ObdOnUdsDidMapper.TryMap(bytes, reply.ExpectedIdentifier16, out bytes, out _))
            {
                return;
            }
        }

        if (reply.ServiceId == 0x03)
        {
            ObdDtcParseResult list = ObdDtcParser.ParseObdResponse(bytes, reply.SourceEcu, 0x03, reply.EvidenceReference);
            if (list is { QueryOutcome: DiagnosticQueryOutcome.PositiveResponse, IsMalformed: false, IsNegativeResponse: false })
            {
                Place(ProductionRuleCatalog.StoredCodes, reply.SourceEcu, reply.EvidenceReference)?
                    .StoredCodeLists.Add(([.. list.Codes.Select(static c => c.DisplayCode).Distinct(StringComparer.Ordinal)], reply.EvidenceReference!));
            }
        }
        else if (ObdPidDecoder.TryParseSupportedPidBitmap(bytes, out _, out _, out _, out _)
            && Place(ProductionRuleCatalog.SupportList, reply.SourceEcu, reply.EvidenceReference) is { } scope)
        {
            scope.HasSupportList = true;
        }
    }

    private RuleScope? Place(string input, string? ecu, DiagnosticEvidenceReference? reference)
    {
        if (string.IsNullOrWhiteSpace(ecu))
        {
            _rejected[input] = "has no ECU name";
            return null;
        }

        if (reference is not { ClockSegmentId: { } segment, TimestampTicks: not null } || !TryGetClock(segment, out Time.ClockSegment? clock))
        {
            _rejected[input] = "has no usable time";
            return null;
        }

        (string, int) key = (ecu.Trim(), segment);
        if (!_scopes.TryGetValue(key, out RuleScope? scope))
        {
            _scopes[key] = scope = new RuleScope(new DerivedSignalScope(key.Item1, clock!));
        }

        return scope;
    }
}
