using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Regressions for the WS-0 core defects: one clock timeline, headerless "please wait", 29-bit headers, readiness rows.</summary>
[TestFixture]
public sealed class Ws0CoreDefectTests
{
    [Test]
    public async Task RecordingTicksNeverGoBackBehindDiscoveryTicks()
    {
        var clock = new ManualElmClock();
        List<SourceEvent> events = await RecordAfterDiscovery(clock, "41 00 00 18 00 00");

        long[] ticks = [.. events.Select(static e => e switch
        {
            EvidenceEvent x => x.Timestamp.Ticks,
            RawObservationEvent x => x.Timestamp.Ticks,
            _ => -1L,
        }).Where(static t => t >= 0)];

        Assert.That(ticks, Is.Ordered);
        // Three discovery replies at 0.4 s each, ten idle seconds, then the 0.4 s 010C reply.
        Assert.That(ticks[^1], Is.EqualTo(11_600_000L));
    }

    [Test]
    public async Task HeaderedDiscoveryRepliesAreRecorded()
    {
        List<SourceEvent> events = await RecordAfterDiscovery(new ManualElmClock(), "7E8 06 41 00 00 18 00 00");

        Assert.That(events.OfType<EvidenceEvent>().Count(static e => e.Channel == "obd/elm/discovery"), Is.EqualTo(3));
    }

    [Test]
    public void HeaderlessPleaseWaitThenTheReplyIsTheReply()
    {
        ElmResponseParseResult r = Parse("010C", "7F 01 78\r41 0C 1A F8\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders, Has.Length.EqualTo(1));
        Assert.That(r.Responders[0].ApplicationPayload, Is.EqualTo(new byte[] { 0x41, 0x0C, 0x1A, 0xF8 }));
    }

    [Test]
    public void HeaderlessPleaseWaitAloneIsATimeoutNotAReply()
    {
        ElmResponseParseResult r = Parse("03", "7F 03 78\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Timeout));
        Assert.That(r.Responders, Is.Empty);
    }

    [Test]
    public void EndlessHeaderlessPleaseWaitIsRefused()
    {
        string waits = string.Concat(Enumerable.Repeat("7F 01 78\r", 9));

        Assert.That(Parse("010C", waits + "41 0C 1A F8\r").Status, Is.EqualTo(ElmResponseStatus.Malformed));
    }

    [TestCase("18 DA F1 10", "18DAF110")]
    [TestCase("1C DA F1 10", "1CDAF110")]
    public void SpacedTwentyNineBitReplyHeaderNamesTheModule(string header, string ecu)
    {
        ElmResponseParseResult r = Parse("010C", header + " 04 41 0C 1A F8\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders[0].SourceEcu, Is.EqualTo(ecu));
        Assert.That(r.Responders[0].ApplicationPayload, Is.EqualTo(new byte[] { 0x41, 0x0C, 0x1A, 0xF8 }));
    }

    [Test]
    public void HeaderlessDataIsNeverMistakenForATwentyNineBitHeader()
    {
        ElmResponseParseResult r = Parse("03", "43 DA F1 10 00\r");

        Assert.That(r.Responders[0].SourceEcu, Is.Null);
        Assert.That(r.Responders[0].ApplicationPayload, Has.Length.EqualTo(5));
    }

    [Test]
    public void UnreadableReadinessBytesAreShownAsInvalidNotBlank()
    {
        DiagnosticInvestigationReport report = WithStatuses(Status("7E8", 1, 0x00, 0x07));

        DiagnosticSensorCatalogRow row = DiagnosticSensorCatalogBuilder.Build(report).Single(x => x.SignalId == "obd.monitor_status");

        Assert.That(row.ValueDisplay, Is.EqualTo("(unreadable readiness bytes)"));
        Assert.That(row.ValidityDisplay, Is.EqualTo("Invalid"));
        Assert.That(DiagnosticSensorCatalogBuilder.BuildHistory(report, row).Single().ValidityDisplay, Is.EqualTo("Invalid"));
    }

    [Test]
    public void ReadinessFromUnknownModulesIsKeptAndNeverMerged()
    {
        DiagnosticInvestigationReport report = WithStatuses(
            Status(null, 1, 0x00, 0x07, 0x00, 0x00),
            Status(null, 2, 0x80, 0x07, 0x00, 0x00));

        DiagnosticSensorCatalogRow[] rows = [.. DiagnosticSensorCatalogBuilder.Build(report).Where(x => x.SignalId == "obd.monitor_status")];

        Assert.That(rows, Has.Length.EqualTo(2));
        Assert.That(rows.Select(x => x.SourceEcu), Is.All.EqualTo("(unknown ECU — unmerged)"));
        Assert.That(rows.Select(x => x.IsAnonymousEcu), Is.All.True);
        Assert.That(rows.Select(x => DiagnosticSensorCatalogBuilder.BuildHistory(report, x).Length), Is.All.EqualTo(1));
    }

    private static ObdMonitorStatus Status(string? ecu, long appendIndex, params byte[] bytes) =>
        new(ecu, false, 0, false, [.. bytes], Convert.ToHexString(bytes),
            new DiagnosticEvidenceReference(null, appendIndex, 1, appendIndex * 1000, appendIndex, ecu, Convert.ToHexString(bytes), false));

    private static DiagnosticInvestigationReport WithStatuses(params ObdMonitorStatus[] statuses) =>
        OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, manualDtcs: null, responses: null, sessionId: "ws0", evidenceDigest: null)
        with { MonitorStatuses = ImmutableArray.Create(statuses) };

    private static ElmResponseParseResult Parse(string command, string reply) =>
        ElmResponseParser.ParseDiagnosticExchange(Op(command), reply);

    private static ElmApprovedOperation Op(string command) =>
        ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? op) ? op! : throw new ArgumentException(command);

    private static async Task<List<SourceEvent>> RecordAfterDiscovery(ManualElmClock clock, string discoveryReply)
    {
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: clock);
        await using var transport = new ScriptedElmTransport((cmd, _) =>
        {
            if (cmd is "0100" or "0120" or "0140" or "010C")
            {
                clock.Advance(TimeSpan.FromMilliseconds(400));
                return cmd == "010C" ? "41 0C 1A F8\r\r>" : discoveryReply + "\r\r>";
            }

            return "OK\r>";
        }, chunkSize: 1000);

        await session.ConnectAsync(transport);
        clock.Advance(TimeSpan.FromSeconds(10));

        await using ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, maxCycles: 1, onObservation: null);
        var events = new List<SourceEvent>();
        await foreach (SourceEvent e in source.ReadAsync())
        {
            events.Add(e);
        }

        return events;
    }
}
