using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class CanSequenceDecoderTests
{
    private static CanRawEnvelopeV1 BenchFrame(byte b0, byte b1, uint canId = 0x100u, bool isExtended = false, bool isRtr = false, byte dlc = 8)
    {
        if (isRtr)
        {
            return new CanRawEnvelopeV1(1, canId, isExtended, true, false, dlc, ImmutableArray<byte>.Empty);
        }

        byte[] full = [b0, b1, 0x0B, 0x31, 0x11, 0x22, 0x33, 0x44];
        return new CanRawEnvelopeV1(1, canId, isExtended, false, false, dlc, [.. full.AsSpan(0, dlc)]);
    }

    private static CanFrameRow Row(long appendIndex, CanRawEnvelopeV1 envelope, long ticks = 0) =>
        new(
            "synth-session",
            appendIndex,
            1,
            ticks,
            appendIndex + 1,
            "can/synthetic/bus1",
            CanFrameValidity.Valid,
            null,
            CanRawEnvelopeV1.FormatId,
            envelope.Encode().Length,
            envelope,
            new CanFrameKey(
                "synth-session",
                1,
                envelope.BusId,
                envelope.IsExtended,
                envelope.CanId,
                envelope.IsRemoteRequest ? CanFrameType.RemoteRequest : CanFrameType.Data));

    [Test]
    public void DecodesWrapSequenceFeFfToFfFfTo0000WithoutDiscontinuity()
    {
        CanFrameRow[] rows =
        [
            Row(10, BenchFrame(0xFE, 0xFF), 0),
            Row(11, BenchFrame(0xFF, 0xFF), 10_000),
            Row(12, BenchFrame(0x00, 0x00), 20_000),
        ];

        CanSequenceProjectionResult result = CanSequenceDecoder.Project(rows, CanSequenceFixtureContext.BenchGenerator);

        Assert.That(result.Summary.ContextApplicable, Is.True);
        Assert.That(result.Summary.DefinitionId, Is.EqualTo("ovl.bench.seq.v1"));
        Assert.That(result.Summary.Units, Is.EqualTo("count"));
        Assert.That(result.Summary.Modulus, Is.EqualTo(65_536));
        Assert.That(result.Summary.DecodedCount, Is.EqualTo(3));
        Assert.That(result.Summary.DiscontinuityCount, Is.EqualTo(0));
        Assert.That(result.Observations, Has.Count.EqualTo(3));

        Assert.That(result.Observations[0].Value, Is.EqualTo(65_534));
        Assert.That(result.Observations[0].AppendIndex, Is.EqualTo(10));
        Assert.That(result.Observations[0].HasDiscontinuity, Is.False);

        Assert.That(result.Observations[1].Value, Is.EqualTo(65_535));
        Assert.That(result.Observations[1].AppendIndex, Is.EqualTo(11));
        Assert.That(result.Observations[1].PreviousAppendIndex, Is.EqualTo(10));
        Assert.That(result.Observations[1].HasDiscontinuity, Is.False);

        Assert.That(result.Observations[2].Value, Is.EqualTo(0));
        Assert.That(result.Observations[2].AppendIndex, Is.EqualTo(12));
        Assert.That(result.Observations[2].PreviousAppendIndex, Is.EqualTo(11));
        Assert.That(result.Observations[2].HasDiscontinuity, Is.False);
    }

    [Test]
    public void SequenceGapIsFlaggedAsDiscontinuityObservation()
    {
        CanFrameRow[] rows =
        [
            Row(5, BenchFrame(0x0A, 0x00), 0),
            Row(6, BenchFrame(0x0C, 0x00), 20_000),
        ];

        CanSequenceProjectionResult result = CanSequenceDecoder.Project(rows, CanSequenceFixtureContext.BenchGenerator);

        Assert.That(result.Summary.DecodedCount, Is.EqualTo(2));
        Assert.That(result.Summary.DiscontinuityCount, Is.EqualTo(1));
        Assert.That(result.Observations[1].Value, Is.EqualTo(12));
        Assert.That(result.Observations[1].PreviousValue, Is.EqualTo(10));
        Assert.That(result.Observations[1].HasDiscontinuity, Is.True);
        Assert.That(result.Observations[1].MissingCountEstimate, Is.EqualTo(1));
        Assert.That(result.Observations[1].ObservationNote, Does.Contain("discontinuity").IgnoreCase);
        Assert.That(result.Observations[1].ObservationNote, Does.Contain("independent of device loss counters"));
    }

    [Test]
    public void ExtendedAliasRtrWrongContextWrongDlcAndObdLikeExampleProduceNoDecodedValueAndNoRpm()
    {
        // Extended alias of 0x100 with 8 bytes
        Assert.That(
            CanSequenceDecoder.TryDecode(BenchFrame(0x01, 0x00, canId: 0x100u, isExtended: true), CanSequenceFixtureContext.BenchGenerator, out CanSequenceReading? extReading),
            Is.False);
        Assert.That(extReading, Is.Null);

        // RTR on standard 0x100 with DLC=8
        Assert.That(
            CanSequenceDecoder.TryDecode(BenchFrame(0x00, 0x00, canId: 0x100u, isRtr: true, dlc: 8), CanSequenceFixtureContext.BenchGenerator, out CanSequenceReading? rtrReading),
            Is.False);
        Assert.That(rtrReading, Is.Null);

        // Wrong source context (Physical origin or wrong fixture ID)
        Assert.That(
            CanSequenceDecoder.TryDecode(BenchFrame(0x01, 0x00), new CanSequenceFixtureContext(EvidenceOrigin.Physical, CanSequenceFixtureContext.BenchGeneratorFixtureId), out CanSequenceReading? physicalReading),
            Is.False);
        Assert.That(physicalReading, Is.Null);
        Assert.That(
            CanSequenceDecoder.TryDecode(BenchFrame(0x01, 0x00), new CanSequenceFixtureContext(EvidenceOrigin.Synthetic, "other-fixture"), out CanSequenceReading? wrongFixtureReading),
            Is.False);
        Assert.That(wrongFixtureReading, Is.Null);

        // Wrong DLC (!= 8), including DLC=2 and DLC=7
        Assert.That(
            CanSequenceDecoder.TryDecode(BenchFrame(0x00, 0x00, dlc: 2), CanSequenceFixtureContext.BenchGenerator, out CanSequenceReading? dlc2Reading),
            Is.False);
        Assert.That(dlc2Reading, Is.Null);
        Assert.That(
            CanSequenceDecoder.TryDecode(BenchFrame(0x00, 0x00, dlc: 7), CanSequenceFixtureContext.BenchGenerator, out CanSequenceReading? dlc7Reading),
            Is.False);
        Assert.That(dlc7Reading, Is.Null);

        // Bench generator 3-byte OBD-like example: 0x18DAF110 EXT DLC=4 [03 41 0C xx]
        var obdLikeEnvelope = new CanRawEnvelopeV1(1, 0x18DAF110u, isExtended: true, isRemoteRequest: false, isErrorFrame: false, 4, [0x03, 0x41, 0x0C, 0x7F]);
        Assert.That(CanSequenceDecoder.TryDecode(obdLikeEnvelope, CanSequenceFixtureContext.BenchGenerator, out CanSequenceReading? obdSeqReading), Is.False);
        Assert.That(obdSeqReading, Is.Null);

        // Interpreting [41 0C 7F] (lacking second RPM byte) through ObdPidDecoder must yield no RPM (never 0)
        DecodedDiagnosticMeasurement rpmAttempt = ObdPidDecoder.DecodeResponse([0x41, 0x0C, 0x7F], "0x18DAF110");
        Assert.That(rpmAttempt.Value, Is.Null);
        Assert.That(rpmAttempt.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.MalformedResponse));
    }
}
