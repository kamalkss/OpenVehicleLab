using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Export;

/// <summary>
/// Everything the report files say about one saved recording. It describes the recording only: codes typed by hand are not
/// part of it. Cited limits, a comparison and a guided test are part of it only when they are handed in.
/// </summary>
/// <param name="FaultReads">For each kind of fault code asked about, whether it was fully read.</param>
/// <param name="Source">Words from <see cref="ShareSafeSummary.DescribeSource"/>.</param>
/// <param name="RecordedUtc">When the recording was started, if known.</param>
public sealed record SessionReport(
    DiagnosticInvestigationReport Report,
    IReadOnlyDictionary<byte, bool> FaultReads,
    string Source,
    string Completeness,
    DateTimeOffset? RecordedUtc = null)
{
    /// <summary>The cited limits the checks ran with. Null when none were loaded.</summary>
    public RuleThresholdPack? AppliedThresholds { get; init; }

    /// <summary>This recording beside earlier healthy ones. It is left out when it judges another recording.</summary>
    public BaselineComparisonResult? Baseline { get; init; }

    /// <summary>A guided test to show. The app's stored results are never read for a report.</summary>
    public GuidedTestResult? GuidedTest { get; init; }

    /// <summary>Reads and analyses a recording.</summary>
    /// <param name="definition">A car definition the person loaded, so that its sensors are in the report too.</param>
    public static async Task<SessionReport> BuildAsync(
        Func<CancellationToken, ValueTask<ICommittedEvidenceReader>> open,
        DateTimeOffset? recordedUtc = null,
        VehicleApplicabilityProfile? profile = null,
        VehicleDefinitionPack? definition = null,
        RuleThresholdPack? thresholds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(open);
        // Citations are free text from a file of the person, and the checks repeat them in their findings.
        thresholds = thresholds is null ? null : ShareSafeText.Scrub(thresholds);
        DiagnosticInvestigationReport report;
        string source;
        string completeness;
        await using (ICommittedEvidenceReader reader = await open(cancellationToken).ConfigureAwait(false))
        {
            report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader, profile, manualDtcs: null, definition, sampleWindow: null, ruleThresholds: thresholds, cancellationToken: cancellationToken).ConfigureAwait(false);
            source = ShareSafeSummary.DescribeSource(reader.Header.Provenance);
            completeness = reader.Header.Completeness.ToString();
        }

        return new SessionReport(report, report.Answers!.FaultReads(), source, completeness, recordedUtc) { AppliedThresholds = thresholds };
    }

    public SessionOverview Overview()
    {
        DiagnosticSensorCatalogRow[] rows = [.. DiagnosticSensorCatalogBuilder.Build(Report).Where(static r => r.ServiceId != 0x09)];
        int measured = rows.Count(static r => r.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded);
        return new SessionOverview(
            [
                .. Report.ReportedDtcs
                    .Select(static c => (c.DisplayCode, c.StatusCategory, c.Namespace, Module: ShareSafeSummary.Module(c.ReportingEcu)))
                    .Distinct()
                    .Select(c => $"{c.DisplayCode} ({c.StatusCategory}), module {c.Module}: {CarKnowledge.For(Report.VehicleProfile).Explain(c.DisplayCode, c.Namespace).Title}"),
            ],
            [
                .. ShareSafeSummary.FaultReads
                    .Where(kind => !FaultReads.GetValueOrDefault(kind.Service))
                    .Select(kind => $"{kind.Name} fault codes: {ShareSafeSummary.DescribeFaultRead(FaultReads, kind.Service, Report.Answers)}"),
            ],
            measured,
            rows.Length - measured)
        {
            CarNote = VehicleCarMatcher.Note(VehicleFingerprinter.Build(Report), Report.VehicleProfile),
        };
    }

    public string WriteSummary() => ShareSafeSummary.Write(Report, FaultReads, Source, Completeness);
}
