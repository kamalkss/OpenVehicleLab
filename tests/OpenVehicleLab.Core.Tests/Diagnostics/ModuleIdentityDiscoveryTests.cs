using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Service 09 parts 04, 06 and 0A are read once per connection. All replies are invented.</summary>
[TestFixture]
public sealed class ModuleIdentityDiscoveryTests
{
    private const string Calibration = "7E8 10 13 49 04 01 41 42 43\r7E8 21 44 45 46 47 48 49 4A\r7E8 22 4B 4C 4D 4E 4F 50";
    private const string CheckNumber = "7E8 07 49 06 01 1A 2B 3C 4D";
    private const string Name = "7E8 10 17 49 0A 01 45 43 4D\r7E8 21 00 2D 45 6E 67 69 6E\r7E8 22 65 00 00 00 00 00 00\r7E8 23 00 00 00 00 00 00 00";
    private const string VinShaped = "1HGCM82633A004352"; // Invented.
    private static readonly string[] IdentityReads = ["0904", "0906", "090A"];

    [TestCase(CheckNumber, Name, "1A2B3C4D", "ECM-Engine")]
    [TestCase("NO DATA", "NO DATA", null, null)]
    [TestCase("7E8 03 7F 09 11", "7E8 03 7F 09 11", null, null)]
    public async Task EveryCommercialAdapterReadsIdentityOnceAndARefusalIsSkipped(
        string checkNumber, string name, string? expectedNumber, string? expectedName)
    {
        foreach (ElmConnectionProfile profile in (ElmConnectionProfile[])
        [
            ElmConnectionProfile.CreateBleAdapter(CarProfile.LexusIs250),
            ElmConnectionProfile.CreateUsbObdAdapter(CarProfile.LexusIs250),
            ElmConnectionProfile.CreateJ2534Adapter(CarProfile.LexusIs250),
        ])
        {
            (IReadOnlyList<string> asked, DiagnosticInvestigationReport report) = await ReadAsync(profile, checkNumber, name);

            Assert.That(asked.Where(static c => c.StartsWith("09", StringComparison.Ordinal) && c != "0900"), Is.EqualTo(IdentityReads));
            Assert.That(report.MalformedResponses, Is.Empty);
            Assert.That(Part(report, 0x04), Is.EqualTo("ABCDEFGHIJKLMNOP"));
            Assert.That(Part(report, 0x06), Is.EqualTo(expectedNumber));
            Assert.That(Part(report, 0x0A), Is.EqualTo(expectedName));
        }
    }

    [Test]
    public void TheVehicleNumberStaysRefused()
    {
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("0902", out _), Is.False);
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("09 02", out _), Is.False);
        Assert.That(ElmOperationPolicy.CalibrationVerificationNumber.WireCommand, Is.EqualTo("0906"));
        Assert.That(ElmOperationPolicy.EcuName.WireCommand, Is.EqualTo("090A"));
    }

    [TestCase(VinShaped)]
    [TestCase("EC " + VinShaped)]
    public void TextInTheShapeOfAVehicleNumberIsNeverKeptAsAName(string sent)
    {
        byte[] reply = [0x49, 0x0A, 0x01, .. Encoding.ASCII.GetBytes(sent.PadRight(20, '\0')[..20])];

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            null, null, [new DiagnosticResponseEnvelope("7E8", 0x09, Convert.ToHexString(reply), ExpectedParameterId: 0x0A)]);

        Assert.That(report.CalibrationIds, Is.Empty);
    }

    private static string? Part(DiagnosticInvestigationReport report, byte part) =>
        report.CalibrationIds.SingleOrDefault(c => c.Part == part)?.Value;

    private static async Task<(IReadOnlyList<string>, DiagnosticInvestigationReport)> ReadAsync(
        ElmConnectionProfile profile, string checkNumber, string name)
    {
        await using var session = new ElmAcquisitionSession(profile with { AdapterVoltageInterval = null });
        var transport = new ScriptedElmTransport((command, _) => command switch
        {
            "ATZ" => "ELM327 v1.5\r>",
            "ATDPN" => "6\r>",
            "0100" => "7E8 06 41 00 00 10 00 00\r>",
            "0904" => Calibration + "\r>",
            "0906" => checkNumber + "\r>",
            "090A" => name + "\r>",
            _ => command.StartsWith("AT", StringComparison.Ordinal) ? "OK\r>" : "NO DATA\r>",
        });
        await session.ConnectAsync(transport);

        var replies = new List<DiagnosticResponseEnvelope>();
        ElmApprovedOperation speed = ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C");
        await using (ElmObservationSource source = session.CreateRecordingSource([speed], TimeSpan.Zero, maxCycles: 5, onObservation: null))
        {
            await foreach (SourceEvent ev in source.ReadAsync(CancellationToken.None))
            {
                if (ev is RawObservationEvent raw && ObdRawEnvelopeV1.TryDecode(raw.Payload, out ObdRawEnvelopeV1? envelope, out _)
                    && envelope is { RequestedService: 0x09 })
                {
                    replies.Add(new DiagnosticResponseEnvelope(
                        envelope.SourceEcu, 0x09, Convert.ToHexString(envelope.ApplicationPayload.AsSpan()),
                        ExpectedParameterId: envelope.RequestedParameter, PayloadKind: envelope.PayloadKind));
                }
            }
        }

        return (transport.WrittenCommands, OfflineDiagnosticInvestigator.Investigate(null, null, replies));
    }
}
