using System.Diagnostics;
using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Explicit 250k CAN and K-line, against pretend adapters only. Every byte here is made up.</summary>
[TestFixture]
public sealed class KLineAndProtocolTests
{
    private static readonly string[] AllSteps = ["ATSP6", "ATSP7", "ATSP8", "ATSP9", "ATSP5", "ATSP3"];
    private static readonly string[] DefaultSteps = ["ATSP6", "ATSP7", "ATSP5", "ATSP3"];
    private static readonly CarProfile With250 = CarProfile.GenericObd with { Try250Kbit = true };

    private static readonly (string?, string)[] TwoModuleCodes = [("KLINE:10", "P0171 P0174 P0300 P0301"), ("KLINE:18", "P0700")];
    private static readonly byte[] SupportedPids = [0x0C, 0x0D];
    private static readonly string[] SoftwareNumber = ["OVL-TEST-01"];

    private static ElmApprovedOperation Op(string command)
    {
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? operation), Is.True, command);
        return operation!;
    }

    /// <summary>Adds the additive checksum of ISO 9141-2 and ISO 14230-4 to a header and payload.</summary>
    private static string KLine(string headerAndPayload) =>
        $"{headerAndPayload} {headerAndPayload.Split(' ').Sum(static b => int.Parse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture)) & 0xFF:X2}";

    [TestCase("48 6B 10 41 00 BE 3E B8 11 C9", "4100BE3EB811")]
    [TestCase("84 F1 10 41 0C 1A F8 E4", "410C1AF8")]
    [TestCase("BUS INIT: ...OK\r48 6B 10 41 00 BE 3E B8 11 C9", "4100BE3EB811")]
    public void AGoodKLineReplyGivesTheSourceModuleAndItsBytes(string text, string payload)
    {
        ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(Op("0100"), text + "\r", kLine: true);

        Assert.That(parsed.Status, Is.EqualTo(ElmResponseStatus.Ok), parsed.ErrorDetail);
        Assert.That(parsed.Responders.Select(static r => (r.SourceEcu, Convert.ToHexString([.. r.ApplicationPayload]))),
            Is.EqualTo(new[] { ((string?)"KLINE:10", payload) }));
    }

    [TestCase("48 6B 10 41 00 BE 3E B8 11 C8")] // checksum one off
    [TestCase("48 6B 10 41 00 BE 3F B8 11 C9")] // one bit of data flipped
    [TestCase("84 F1 10 41 0C 1A F8 E5")]
    [TestCase("83 F1 10 41 0C 1A F8 E3")] // length byte says three bytes, four came
    [TestCase("48 6B 10 C3")] // no data at all
    [TestCase("41 00 BE 3E B8 11")] // header missing
    [TestCase("7E8 06 41 00 BE 3E B8 11")] // a CAN line on a K-line link
    [TestCase("48 6B 10 41 00 BE 3E B8 11 C9\r48 6B 11 41 00 80 00 00 00 00")] // one good, one bad
    public void AKLineReplyThatIsNotWholeIsRefused(string text)
    {
        ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(Op("0100"), text + "\r", kLine: true);

        Assert.That(parsed.Status, Is.EqualTo(ElmResponseStatus.Malformed));
        Assert.That(parsed.Responders, Is.Empty);
    }

    [Test]
    public void AFailedKLineWakeUpIsNotAReply() =>
        Assert.That(ElmResponseParser.ParseDiagnosticExchange(Op("0100"), "BUS INIT: ...ERROR\r", kLine: true).Status,
            Is.EqualTo(ElmResponseStatus.BusInitError));

    [Test]
    public void SeveralKLineMessagesOfOneModuleAreJoinedAndTheirCodesRead()
    {
        string text = KLine("48 6B 10 43 01 71 01 74 03 00") + "\r" + KLine("48 6B 18 43 07 00 00 00 00 00") + "\r" + KLine("48 6B 10 43 03 01 00 00 00 00") + "\r";

        ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, text, kLine: true);

        Assert.That(parsed.Status, Is.EqualTo(ElmResponseStatus.Ok), parsed.ErrorDetail);
        Assert.That(parsed.Responders.Select(static r => (r.SourceEcu, Codes: ObdDtcParser.ParseObdResponse(r.ApplicationPayload.AsSpan(), r.SourceEcu, 0x03)))
                .Select(static r => (r.SourceEcu, string.Join(' ', r.Codes.Codes.Select(static c => c.DisplayCode)))),
            Is.EqualTo(TwoModuleCodes));
    }

    [Test]
    public void ACutOffKLineCodeListIsRefused() =>
        Assert.That(ObdDtcParser.ParseObdResponse([0x43, 0x01, 0x71, 0x01], "KLINE:10", 0x03).IsMalformed, Is.True);

    [Test]
    public void ASoftwareNumberSpreadOverKLineMessagesIsJoinedInOrder()
    {
        string Line(int number, string four) => KLine($"48 6B 10 49 04 {number:X2} {four}");
        string[] lines = [Line(1, "4F 56 4C 2D"), Line(2, "54 45 53 54"), Line(3, "2D 30 31 00"), Line(4, "00 00 00 00")];

        ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.CalibrationId, string.Join('\r', lines) + "\r", kLine: true);
        Assert.That(parsed.Status, Is.EqualTo(ElmResponseStatus.Ok), parsed.ErrorDetail);
        ElmParsedResponderPayload reply = parsed.Responders.Single();
        Assert.That(ObdCalibrationId.TryParseResponse(reply.ApplicationPayload.AsSpan(), reply.SourceEcu, out var ids), Is.True);
        Assert.That(ids.Select(static i => i.Value), Is.EqualTo(SoftwareNumber));

        // A message that went missing is never papered over.
        ElmResponseParseResult gap = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.CalibrationId, string.Join('\r', lines[0], lines[2], lines[3]) + "\r", kLine: true);
        Assert.That(gap.Status, Is.EqualTo(ElmResponseStatus.Malformed));
    }

    [TestCase("ATSP8")]
    [TestCase("ATSP9")]
    [TestCase("ATSP5")]
    [TestCase("ATSP3")]
    public void TheNewProtocolSettingsAreApprovedAdapterSettings(string command)
    {
        Assert.That(Op(command).IsAdapterConfig, Is.True);
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("ATSPA", out _), Is.False);
    }

    /// <summary>An adapter whose car answers on one protocol setting only.</summary>
    private static ScriptedElmTransport Car(string answering, string silent = "NO DATA")
    {
        string selected = string.Empty;
        return new ScriptedElmTransport((command, _) =>
        {
            selected = command.StartsWith("ATSP", StringComparison.Ordinal) ? command : selected;
            bool kLine = selected is "ATSP5" or "ATSP3";
            string reply = command switch
            {
                "ATZ" => "ELM327 v1.5",
                "ATDPN" => selected[^1..],
                _ when command.StartsWith("AT", StringComparison.Ordinal) => "OK",
                _ when selected != answering => silent,
                "0100" => kLine ? KLine("48 6B 10 41 00 00 18 00 00") : "7E8 06 41 00 00 18 00 00",
                _ => "NO DATA",
            };
            return reply + "\r\r>";
        });
    }

    [TestCase("ATSP6", "NO DATA")]
    [TestCase("ATSP7", "CAN ERROR")]
    [TestCase("ATSP8", "UNABLE TO CONNECT")]
    [TestCase("ATSP9", "NO DATA")]
    [TestCase("ATSP5", "NO DATA")]
    [TestCase("ATSP3", "BUS INIT: ...ERROR")]
    public async Task TheStepsStopAtTheFirstSettingThatAnswersAndNeverSearchByThemselves(string answering, string silent)
    {
        ScriptedElmTransport adapter = Car(answering, silent);
        bool slow = answering is "ATSP8" or "ATSP9";
        string[] steps = slow ? AllSteps : DefaultSteps;
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBleAdapter(slow ? With250 : CarProfile.GenericObd));

        await session.ConnectAsync(adapter);

        string[] tried = steps.Take(Array.IndexOf(steps, answering) + 1).ToArray();
        Assert.That(adapter.WrittenCommands.Where(static c => c.StartsWith("ATSP", StringComparison.Ordinal)), Is.EqualTo(tried));
        Assert.That(adapter.WrittenCommands, Has.None.EqualTo("ATSP0"));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        Assert.That(session.ProtocolDescription, Is.EqualTo(answering[^1..]));
        Assert.That(session.DiscoveredSupportedPids, Is.EquivalentTo(SupportedPids));
    }

    [TestCase(false, 4)]
    [TestCase(true, 6)]
    public async Task ACarThatAnswersNoSettingIsLeftAlone(bool try250, int asked)
    {
        ScriptedElmTransport adapter = Car("none");
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateUsbObdAdapter(try250 ? With250 : CarProfile.GenericObd));

        InvalidOperationException? stopped = Assert.ThrowsAsync<InvalidOperationException>(async () => await session.ConnectAsync(adapter));

        Assert.That(stopped!.Message, Does.Contain("K-line").And.Contain("ignition"));
        Assert.That(adapter.WrittenCommands.Where(static c => c == "0100"), Has.Exactly(asked).Items);
        Assert.That(adapter.WrittenCommands.Any(static c => c is "ATSP8" or "ATSP9"), Is.EqualTo(try250));
        Assert.That(adapter.IsDisposed, Is.True);
    }

    [Test]
    public async Task OnKLineOneValueIsAskedAtATimeSlowlyAndWithoutCanOnlyReads()
    {
        ScriptedElmTransport adapter = Car("ATSP5");
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBleAdapter(CarProfile.GenericObd) with { UseReplyCounts = true });
        await session.ConnectAsync(adapter);
        session.UseReplyCount = true;

        Assert.That(session.CanBatch, Is.False);
        Assert.That(session.UseReplyCount, Is.False);
        Assert.That(session.IsBlocked(ElmOperationPolicy.MisfireMonitors[0]), Is.True, "Mode 06 is decoded for CAN only");
        Assert.That(session.ReplyTimeout, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(12)));

        var watch = Stopwatch.StartNew();
        await session.ExecuteExchangeAsync(Op("010C"));
        await session.ExecuteExchangeAsync(Op("010D"));
        await session.ExecuteExchangeAsync(Op("010C"));
        Assert.That(watch.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(290)));
    }

    [TestCase("ATSP6", 10.8)]
    [TestCase("ATSP8", 21.6)]
    public async Task ASlowerCanBusIsAskedMoreSlowly(string answering, double milliseconds)
    {
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBleAdapter(With250));
        await session.ConnectAsync(Car(answering));

        await session.ExecuteExchangeAsync(Op("010C"));

        // One frame out and one back, at most 5 % of a 500 kbit/s bus.
        Assert.That(session.CarSpacing.TotalMilliseconds, Is.EqualTo(milliseconds).Within(0.1));
    }

    [TestCase(nameof(CarProfile.LexusIs250), "ATSP6")]
    [TestCase(nameof(CarProfile.HondaCrV), "ATSP7")]
    public void ACarWithAKnownProtocolKeepsItsOneSetting(string name, string setting)
    {
        CarProfile car = name == nameof(CarProfile.LexusIs250) ? CarProfile.LexusIs250 : CarProfile.HondaCrV;
        ElmConnectionProfile profile = ElmConnectionProfile.CreateBleAdapter(car);

        Assert.That(profile.DetectsProtocol, Is.False);
        Assert.That(profile.InitializationSequence.Select(static o => o.WireCommand).Where(static c => c.StartsWith("ATSP", StringComparison.Ordinal)),
            Is.EqualTo(new[] { setting }));
    }
}
