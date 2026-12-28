using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// SB14. Offline model of a future single-transceiver diagnostic reader. Everything here is synthetic and in memory:
/// no port, no transport, no transmit primitive. Responder names are synthetic labels, never CAN identifiers.
/// Expected values are calculated independently in the comments (J1979 scaling), then checked through ObdPidCatalog.
/// </summary>
[TestFixture]
public sealed class SingleRequestDiagnosticReaderTests
{
    private const int FailThreshold = 3;

    // Bitmap for range 0x00: bit 31 is PID 0x01, so PID 0x05 is bit 27 and PID 0x0C is bit 20.
    private const uint BitmapCoolantAndRpm = (1u << 27) | (1u << 20);
    private const uint BitmapCoolantOnly = 1u << 27;

    private static readonly ResponderId EcuA = new("SYN-A");
    private static readonly ResponderId EcuB = new("SYN-B");
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromMilliseconds(100);

    private static readonly ActiveReadOperation Discovery = ActiveReadOperation.Mode01(0x00);
    private static readonly ActiveReadOperation EngineSpeed = ActiveReadOperation.Mode01(0x0C);
    private static readonly ActiveReadOperation Coolant = ActiveReadOperation.Mode01(0x05);

    [Test]
    public void CatalogDecodesTheReferenceVectors()
    {
        // 41 0C 0F A0: ((0x0F * 256) + 0xA0) / 4 = (3840 + 160) / 4 = 1000 rpm.
        Assert.That(ObdPidCatalog.TryGet(0x0C, out ObdPidDefinition? rpm), Is.True);
        Assert.That(rpm!.DecodeValue([0x0F, 0xA0]), Is.EqualTo(new FixedPointValue(100_000, -2)));

        // 41 05 7D: 0x7D - 40 = 125 - 40 = 85 degC.
        Assert.That(ObdPidCatalog.TryGet(0x05, out ObdPidDefinition? coolant), Is.True);
        Assert.That(coolant!.DecodeValue([0x7D]), Is.EqualTo(new FixedPointValue(85, 0)));
    }

    [Test]
    public void MatchingRpmReplyYields1000Rpm()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]));
        world.Discover(EcuA);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        world.Clock.Advance(TimeSpan.FromMilliseconds(20));
        ActiveReadReplyRecord reply = world.DeliverAll().Single();

        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(reply.Disposition, Is.EqualTo(ActiveReadReplyDisposition.Attached));
        Assert.That(reply.ExchangeSequence, Is.EqualTo(exchange.Sequence));
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));
        Assert.That(done.Measurement!.Value, Is.EqualTo(new FixedPointValue(100_000, -2)));
        Assert.That(done.Measurement.Unit, Is.EqualTo("rpm"));
        Assert.That(done.Measurement.Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(done.Measurement.EvidenceReference!.RawHex, Is.EqualTo("410C0FA0"));
        Assert.That(done.Measurement.SourceEcu, Is.EqualTo("SYN-A"));
        Assert.That(done.Plan.Operation.SourceReference, Is.EqualTo("SAE J1979 PID 0C"));
        Assert.That(done.Plan.Expected.ResponseService, Is.EqualTo(0x41));
        Assert.That(done.Plan.Expected.DataLength, Is.EqualTo(2));
        Assert.That(done.CompletedElapsed, Is.EqualTo(exchange.StartedElapsed + TimeSpan.FromMilliseconds(20)));
    }

    [Test]
    public void MatchingCoolantReplyYields85DegC()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, coolant: [0x7D]));
        world.Discover(EcuA);

        ActiveReadExchange exchange = world.BeginOk(Coolant, EcuA);
        world.DeliverAll();

        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));
        Assert.That(done.Measurement!.Value, Is.EqualTo(new FixedPointValue(85, 0)));
        Assert.That(done.Measurement.Unit, Is.EqualTo("degC"));
    }

    [Test]
    public void ZeroRpmStaysAValidValueNotAbsence()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x00, 0x00]));
        world.Discover(EcuA);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        world.DeliverAll();

        DecodedDiagnosticMeasurement measurement = world.Reader.GetExchange(exchange.Sequence).Measurement!;
        Assert.That(measurement.Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(measurement.Value, Is.Not.Null);
        Assert.That(measurement.Value!.Value.Mantissa, Is.Zero);
    }

    [Test]
    public void MissingSupportIsRefusedBeforeAnyRequest()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]),
            b: Ecu(EcuB, BitmapCoolantOnly, rpm: [0x0F, 0xA0]));

        // No bitmap yet: support is unknown, which is not permission to schedule.
        ActiveReadBeginResult unknown = world.Reader.TryBegin(EngineSpeed, EcuA, Deadline);
        Assert.That(unknown.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.SupportNotDeclared));

        world.Discover(EcuB);
        int acceptedBefore = world.Responder.AcceptedCount;
        ActiveReadBeginResult unsupported = world.Reader.TryBegin(EngineSpeed, EcuB, Deadline);

        Assert.That(unsupported.Exchange, Is.Null);
        Assert.That(unsupported.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.DeclaredUnsupported));
        Assert.That(unsupported.Refusal.Detail, Does.Contain("SYN-B").And.Contain("0x0C"));
        Assert.That(world.Responder.AcceptedCount, Is.EqualTo(acceptedBefore), "a refused plan never reaches the responder");
        Assert.That(world.Reader.Refusals, Has.Count.EqualTo(2));
    }

    [Test]
    public void SilentResponderTimesOutAtTheFiniteDeadlineWithNoValue()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        Assert.That(world.DeliverAll(), Is.Empty);
        world.Clock.Advance(Deadline - TimeSpan.FromTicks(1));
        world.Reader.Poll();
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Pending));

        world.Clock.Advance(TimeSpan.FromTicks(1));
        world.Reader.Poll();

        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.Timeout));
        Assert.That(done.Measurement, Is.Null);
        Assert.That(done.CompletedElapsed, Is.EqualTo(exchange.DeadlineElapsed));
        Assert.That(done.FailureReason, Does.Contain("deadline"));
        Assert.That(world.Ledger.BuildView(0x01, 0x0C, FailThreshold).PerResponder.Single().ConsecutiveFailures, Is.EqualTo(1));
    }

    [Test]
    public void NegativeReplyCompletesTheExchangeWithoutAValue()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.NegativeConditionsNotCorrect)));
        world.Discover(EcuA);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        ActiveReadReplyRecord reply = world.DeliverAll().Single();

        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(reply.Disposition, Is.EqualTo(ActiveReadReplyDisposition.Attached));
        Assert.That(reply.RawHex, Is.EqualTo("7F0122"));
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.NegativeResponse));
        Assert.That(done.Measurement!.Value, Is.Null);
        Assert.That(done.Measurement.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.NegativeResponse));
        Assert.That(done.FailureReason, Does.Contain("nrc=0x22"));
    }

    [Test]
    public void LateReplyNeverAttachesToALaterRequest()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D]));
        world.Discover(EcuA);

        ActiveReadExchange first = world.BeginOk(EngineSpeed, EcuA);
        ImmutableArray<SyntheticReply> held = world.Responder.DrainReplies();
        world.Clock.Advance(Deadline);
        world.Reader.Poll();
        Assert.That(world.Reader.GetExchange(first.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Timeout));

        // A new request inside the quiet period is refused: an old reply could still be in flight.
        ActiveReadBeginResult tooSoon = world.Reader.TryBegin(Coolant, EcuA, Deadline);
        Assert.That(tooSoon.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.QuietPeriod));

        world.Clock.Advance(TimeSpan.FromMilliseconds(30));
        ActiveReadReplyRecord late = world.Reader.Receive(held.Single());
        Assert.That(late.Disposition, Is.EqualTo(ActiveReadReplyDisposition.LateAfterTimeout));
        Assert.That(late.ExchangeSequence, Is.Null, "a late reply is never attached");
        Assert.That(late.Reason, Does.Contain($"#{first.Sequence}"));

        world.Clock.Advance(QuietPeriod);
        ActiveReadExchange second = world.BeginOk(Coolant, EcuA);

        // The stale RPM reply, replayed now, matches the poisoned (SYN-A, 01, 0C): ambiguous, so it is never evidence (14.5).
        ActiveReadReplyRecord stale = world.Reader.Receive(held.Single());
        Assert.That(stale.Disposition, Is.EqualTo(ActiveReadReplyDisposition.AmbiguousAfterTimeout));
        Assert.That(world.Reader.GetExchange(second.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Pending));

        world.DeliverAll();
        ActiveReadExchange secondDone = world.Reader.GetExchange(second.Sequence);
        Assert.That(secondDone.Measurement!.Value, Is.EqualTo(new FixedPointValue(85, 0)));
        Assert.That(world.Reader.GetExchange(first.Sequence).Measurement, Is.Null, "the timed-out exchange stays without a value");
    }

    [Test]
    public void ReplyFromTheWrongEcuIsNotAttached()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)),
            b: Ecu(EcuB, BitmapCoolantAndRpm, rpm: [0x12, 0x34]));
        world.Discover(EcuA);
        world.Discover(EcuB);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        ActiveReadReplyRecord fromB = world.DeliverAll().Single();

        Assert.That(fromB.From, Is.EqualTo(EcuB));
        Assert.That(fromB.Disposition, Is.EqualTo(ActiveReadReplyDisposition.WrongResponder));
        Assert.That(fromB.ExchangeSequence, Is.Null);
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Pending));

        world.Clock.Advance(Deadline);
        world.Reader.Poll();
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Timeout));
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Measurement, Is.Null);
    }

    [Test]
    public void PositiveFromEcuThatDeclaredUnsupportedIsConflict()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]),
            b: Ecu(EcuB, BitmapCoolantOnly, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.PositiveDespiteBitmap)));
        world.Discover(EcuA);
        world.Discover(EcuB);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        ImmutableArray<ActiveReadReplyRecord> replies = world.DeliverAll();

        Assert.That(replies.Select(static r => r.Disposition), Is.EquivalentTo(new[]
        {
            ActiveReadReplyDisposition.Attached,
            ActiveReadReplyDisposition.WrongResponder,
        }));
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Measurement!.SourceEcu, Is.EqualTo("SYN-A"));

        ParameterCapabilityView view = world.Ledger.BuildView(0x01, 0x0C, FailThreshold);
        Assert.That(view.PerResponder, Has.Length.EqualTo(2));
        Assert.That(view.PerResponder.Single(static c => c.Responder == EcuA).State, Is.EqualTo(CapabilityEvidenceState.Observed));
        Assert.That(view.PerResponder.Single(static c => c.Responder == EcuB).State, Is.EqualTo(CapabilityEvidenceState.Conflict));

        ActiveReadReplyRecord fromB = replies.Single(static r => r.From == EcuB);
        Assert.That(world.Ledger.GetSourceReplies(EcuB, 0x01, 0x0C), Does.Contain(fromB.ArrivalOrder));
    }

    [Test]
    public void UnknownResponderStaysSeparateFromNamedEcus()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        ActiveReadReplyRecord anonymous = world.Reader.Receive(new SyntheticReply(ResponderId.Unknown, [0x41, 0x0C, 0x0F, 0xA0]));

        Assert.That(anonymous.Disposition, Is.EqualTo(ActiveReadReplyDisposition.UnknownResponder));
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Pending));

        ParameterCapabilityView view = world.Ledger.BuildView(0x01, 0x0C, FailThreshold);
        Assert.That(view.UnknownResponderPositiveCount, Is.EqualTo(1));
        Assert.That(view.PerResponder.Select(static c => c.Responder), Is.EqualTo(new[] { EcuA }));
        Assert.That(view.PerResponder.Single().Positives, Is.Zero, "an unknown positive is never promoted to a named ECU");
        Assert.That(view.PerResponder.Single().State, Is.EqualTo(CapabilityEvidenceState.DeclaredSupported));
    }

    [Test]
    public void UnknownTargetIsRefused()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm));

        ActiveReadBeginResult result = world.Reader.TryBegin(Discovery, ResponderId.Unknown, Deadline);

        Assert.That(result.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.UnknownResponder));
        Assert.That(world.Responder.AcceptedCount, Is.Zero);
    }

    [Test]
    public void MultiFrameWorkIsRefusedByThePlanValidator()
    {
        // The host allowlist deliberately contains Service 09 InfoType 02, so the refusal comes from the
        // single-frame rule (1 + 1 + 18 bytes > 7), not from the allowlist.
        var host = new ActiveReadAllowlist("host-test", [(0x01, 0x00), (0x09, 0x02)]);
        var world = World.Create(hostAllowlist: host, a: Ecu(EcuA, BitmapCoolantAndRpm));

        ActiveReadBeginResult result = world.Reader.TryBegin(new ActiveReadOperation(0x09, 0x02, "SAE J1979 Service 09 InfoType 02"), EcuA, Deadline);

        Assert.That(result.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.MultiFrameRefused));
        Assert.That(result.Refusal.Detail, Does.Contain("flow control"));
        Assert.That(world.Responder.AcceptedCount, Is.Zero);
    }

    [Test]
    public void ReplyNeedingMultiFrameTransportIsRefusedAndNotDecoded()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.MultiFrameReply)));
        world.Discover(EcuA);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        ActiveReadReplyRecord reply = world.DeliverAll().Single();

        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(reply.Disposition, Is.EqualTo(ActiveReadReplyDisposition.MultiFrameRefused));
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.MultiFrameRefused));
        Assert.That(done.Measurement, Is.Null);
    }

    [Test]
    public void TruncatedReplyIsMalformedWithNoValue()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.TruncatedReply)));
        world.Discover(EcuA);

        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        world.DeliverAll();

        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.MalformedResponse));
        Assert.That(done.Measurement!.Value, Is.Null);
        Assert.That(done.FailureReason, Does.Contain("requires 2 data byte(s)"));
    }

    [Test]
    public void HostAllowlistRefusesBeforeTheResponderIsReached()
    {
        var host = new ActiveReadAllowlist("host-test", [(0x01, 0x00), (0x01, 0x0C)]);
        var world = World.Create(hostAllowlist: host, a: Ecu(EcuA, BitmapCoolantAndRpm, coolant: [0x7D]));
        world.Discover(EcuA);
        int acceptedBefore = world.Responder.AcceptedCount;

        ActiveReadBeginResult result = world.Reader.TryBegin(Coolant, EcuA, Deadline);

        Assert.That(result.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.NotAllowlistedByHost));
        Assert.That(result.Refusal.Detail, Does.Contain("host-test"));
        Assert.That(world.Responder.AcceptedCount, Is.EqualTo(acceptedBefore));
    }

    [Test]
    public void ResponderAllowlistRefusesIndependentlyOfTheHost()
    {
        var device = new ActiveReadAllowlist("device-test", [(0x01, 0x00), (0x01, 0x0C)]);
        var world = World.Create(deviceAllowlist: device, a: Ecu(EcuA, BitmapCoolantAndRpm, coolant: [0x7D]));
        world.Discover(EcuA);

        ActiveReadBeginResult result = world.Reader.TryBegin(Coolant, EcuA, Deadline);

        Assert.That(result.Exchange, Is.Null);
        Assert.That(result.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.NotAllowlistedByResponder));
        Assert.That(result.Refusal.Detail, Does.Contain("device-test"));
        Assert.That(world.Responder.DrainReplies(), Is.Empty);
        Assert.That(world.Reader.Outstanding, Is.Null, "a device refusal leaves nothing outstanding");
    }

    [Test]
    public void OnlyOneRequestMayBeOutstanding()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D]));
        world.Discover(EcuA);

        ActiveReadExchange first = world.BeginOk(EngineSpeed, EcuA);
        ActiveReadBeginResult second = world.Reader.TryBegin(Coolant, EcuA, Deadline);

        Assert.That(second.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.RequestOutstanding));
        Assert.That(second.Refusal.Detail, Does.Contain($"#{first.Sequence}"));
        Assert.That(world.Reader.Outstanding!.Sequence, Is.EqualTo(first.Sequence));
    }

    [Test]
    public void ResponseWindowStaysOpenUntilTheDeadlineAfterTheTargetReplies()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D]));
        world.Discover(EcuA);

        ActiveReadExchange first = world.BeginOk(EngineSpeed, EcuA);
        ImmutableArray<SyntheticReply> replies = world.Responder.DrainReplies();
        world.Reader.Receive(replies.Single());
        Assert.That(world.Reader.GetExchange(first.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));

        ActiveReadBeginResult overlap = world.Reader.TryBegin(Coolant, EcuA, Deadline);
        Assert.That(overlap.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.RequestOutstanding));

        world.Clock.Advance(Deadline);
        Assert.That(world.Reader.TryBegin(Coolant, EcuA, Deadline).Exchange, Is.Not.Null);
        Assert.That(world.Reader.GetExchange(first.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse), "closing the window does not turn a reply into a timeout");
        Assert.That(world.Positives(EcuA, 0x0C), Is.EqualTo(1));
    }

    [Test]
    public void DeadlineMustBeFiniteAndBounded()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm));
        TimeSpan[] invalid = [TimeSpan.Zero, TimeSpan.FromMilliseconds(-1), Timeout.InfiniteTimeSpan, TimeSpan.MaxValue, TimeSpan.FromSeconds(2)];

        foreach (TimeSpan deadline in invalid)
        {
            ActiveReadBeginResult result = world.Reader.TryBegin(Discovery, EcuA, deadline);
            Assert.That(result.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.InvalidDeadline), deadline.ToString());
        }

        Assert.That(world.Responder.AcceptedCount, Is.Zero);
    }

    [Test]
    public void ReplyWithNothingOutstandingIsUnsolicited()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm));

        ActiveReadReplyRecord reply = world.Reader.Receive(new SyntheticReply(EcuA, [0x41, 0x0C, 0x0F, 0xA0]));

        Assert.That(reply.Disposition, Is.EqualTo(ActiveReadReplyDisposition.Unsolicited));
        Assert.That(world.Ledger.BuildView(0x01, 0x0C, FailThreshold).PerResponder, Is.Empty);
    }

    // ---- 14.1 Decode fully before any ledger write, for the responder that sent the reply only ----

    [TestCase("410C", TestName = "NonTargetReply_NoData")]
    [TestCase("410C0F", TestName = "NonTargetReply_OneDataByte")]
    [TestCase("410C0FA000", TestName = "NonTargetReply_ThreeDataBytes")]
    [TestCase("410C0FA0000000", TestName = "NonTargetReply_SevenBytesStillSingleFrameButWrongLength")]
    [TestCase("410C0FA000000000", TestName = "NonTargetReply_EightBytesNeedMultiFrame")]
    [TestCase("7F01", TestName = "NonTargetReply_TwoByteNegative")]
    public void MalformedReplyFromAnotherEcuIsNotEvidence(string hex)
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)),
            b: Ecu(EcuB, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]));
        world.Discover(EcuA);
        world.Discover(EcuB);
        world.BeginOk(EngineSpeed, EcuA);

        ActiveReadReplyRecord record = world.Inject(EcuB, hex);

        Assert.That(record.Disposition, Is.Not.EqualTo(ActiveReadReplyDisposition.Attached));
        Assert.That(world.Positives(EcuB, 0x0C), Is.Zero, "a malformed reply is not a positive for the ECU that sent it");
        Assert.That(world.Failures(EcuB, 0x0C), Is.Zero);
        Assert.That(world.Reader.Outstanding!.Status, Is.EqualTo(ActiveReadExchangeStatus.Pending));
    }

    [TestCase("410C", TestName = "UnknownReply_NoData")]
    [TestCase("410C0FA0AA", TestName = "UnknownReply_LongData")]
    [TestCase("410C0FA000000000", TestName = "UnknownReply_EightBytes")]
    public void MalformedReplyFromAnUnknownResponderIsNotCounted(string hex)
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);
        world.BeginOk(EngineSpeed, EcuA);

        ActiveReadReplyRecord record = world.Inject(ResponderId.Unknown, hex);

        Assert.That(record.Disposition, Is.EqualTo(ActiveReadReplyDisposition.UnknownResponder));
        Assert.That(world.Ledger.BuildView(0x01, 0x0C, FailThreshold).UnknownResponderPositiveCount, Is.Zero);
    }

    [TestCase("4100FF", TestName = "OtherEcuBitmap_Short")]
    [TestCase("4100FFFFFFFFAA", TestName = "OtherEcuBitmap_Long")]
    public void MalformedBitmapFromAnotherEcuDeclaresNothing(string hex)
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm),
            b: Ecu(EcuB, BitmapCoolantAndRpm));
        world.BeginOk(Discovery, EcuA);

        world.Inject(EcuB, hex);

        Assert.That(world.Ledger.Declared(EcuB, 0x01, 0x0C), Is.Null);
        Assert.That(world.Ledger.Declared(EcuB, 0x01, 0x05), Is.Null);
    }

    [Test]
    public void ValidReplyFromAnotherEcuIsEvidenceForThatEcuOnly()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)),
            b: Ecu(EcuB, BitmapCoolantAndRpm, rpm: [0x12, 0x34]));
        world.Discover(EcuA);
        world.Discover(EcuB);
        world.BeginOk(EngineSpeed, EcuA);

        world.Inject(EcuB, "410C1234");

        Assert.That(world.Positives(EcuB, 0x0C), Is.EqualTo(1));
        Assert.That(world.Positives(EcuA, 0x0C), Is.Zero);
        Assert.That(world.Reader.Outstanding!.Status, Is.EqualTo(ActiveReadExchangeStatus.Pending));
    }

    // ---- 14.2 A malformed negative is MalformedResponse, taken from the decoder's outcome ----

    [TestCase("7F01", TestName = "Negative_TwoBytes")]
    [TestCase("7F012233", TestName = "Negative_FourBytes")]
    [TestCase("7F0178AA", TestName = "Negative_PendingCodeButFourBytes")]
    public void MalformedNegativeFromTheTargetIsMalformedNotNegative(string hex)
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);
        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);

        world.Inject(EcuA, hex);

        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.MalformedResponse));
        Assert.That(done.FailureReason, Does.Contain("Malformed negative response length"));
        Assert.That(done.Measurement!.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.MalformedResponse));
        Assert.That(world.Failures(EcuA, 0x0C), Is.EqualTo(1));
    }

    [Test]
    public void WellFormedNegativeStaysNegative()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);
        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);

        world.Inject(EcuA, "7F0111");

        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.NegativeResponse));
    }

    // ---- 14.3 Response pending (NRC 0x78) keeps the exchange open under a bounded extended deadline ----

    [Test]
    public void ResponsePendingKeepsTheExchangeOpenAndNoFailureIsRecorded()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);
        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);

        world.Clock.Advance(TimeSpan.FromMilliseconds(80));
        ActiveReadReplyRecord pending = world.Inject(EcuA, "7F0178");
        world.Clock.Advance(TimeSpan.FromMilliseconds(80));
        world.Reader.Poll();

        Assert.That(pending.Disposition, Is.EqualTo(ActiveReadReplyDisposition.ResponsePending));
        ActiveReadExchange open = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(open.Status, Is.EqualTo(ActiveReadExchangeStatus.Pending), "160 ms is past the original 100 ms deadline");
        Assert.That(open.DeadlineElapsed, Is.GreaterThan(exchange.DeadlineElapsed));
        Assert.That(world.Failures(EcuA, 0x0C), Is.Zero);

        world.Inject(EcuA, "410C0FA0");
        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));
        Assert.That(done.Measurement!.Value, Is.EqualTo(new FixedPointValue(100_000, -2)));
    }

    [Test]
    public void ResponsePendingForeverEndsInATimeoutAtTheBoundedDeadline()
    {
        var limits = new ActiveReadLimits { MaxExtendedDeadline = TimeSpan.FromMilliseconds(300) };
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)), limits: limits);
        world.Discover(EcuA);
        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);

        for (int i = 0; i < 3; i++)
        {
            world.Clock.Advance(TimeSpan.FromMilliseconds(90));
            world.Inject(EcuA, "7F0178");
        }

        // 270 ms elapsed: still open, but the deadline never goes beyond start + 300 ms however many pendings arrive.
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Pending));
        Assert.That(world.Reader.GetExchange(exchange.Sequence).DeadlineElapsed, Is.EqualTo(exchange.StartedElapsed + TimeSpan.FromMilliseconds(300)));

        world.Clock.Advance(TimeSpan.FromMilliseconds(30));
        ActiveReadReplyRecord late = world.Inject(EcuA, "7F0178");

        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.Timeout));
        Assert.That(late.Disposition, Is.Not.EqualTo(ActiveReadReplyDisposition.ResponsePending));
        Assert.That(world.Failures(EcuA, 0x0C), Is.EqualTo(1), "only the timeout counts as a failure");
    }

    [Test]
    public void ResponsePendingFromAnotherEcuDoesNotExtendTheTargetsDeadline()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)),
            b: Ecu(EcuB, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);
        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);

        world.Clock.Advance(TimeSpan.FromMilliseconds(80));
        world.Inject(EcuB, "7F0178");

        Assert.That(world.Reader.GetExchange(exchange.Sequence).DeadlineElapsed, Is.EqualTo(exchange.DeadlineElapsed));
    }

    // ---- 14.4 Fixed capacities, counted drops, an explicit incomplete flag ----

    [Test]
    public void ExchangeCapacityRefusesNewRequestsAndCountsThem()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D]),
            limits: new ActiveReadLimits { MaxExchanges = 3 });
        world.Discover(EcuA);
        world.Cycle(EngineSpeed, EcuA);
        world.Cycle(Coolant, EcuA);
        Assert.That(world.Reader.IsComplete, Is.True);

        ActiveReadBeginResult refused = world.Reader.TryBegin(Coolant, EcuA, Deadline);

        Assert.That(refused.Exchange, Is.Null);
        Assert.That(refused.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.CapacityExhausted));
        Assert.That(world.Reader.Exchanges, Has.Count.EqualTo(3));
        Assert.That(world.Reader.CapacityRefusalCount, Is.EqualTo(1));
        Assert.That(world.Reader.IsComplete, Is.False);
    }

    [Test]
    public void ReplyCapacityDropsAndCountsFurtherRepliesThenRefusesRequests()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)),
            b: Ecu(EcuB, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]),
            limits: new ActiveReadLimits { MaxReplies = 2 });
        world.Discover(EcuA);
        world.BeginOk(EngineSpeed, EcuA);
        world.Inject(EcuB, "410C0FA0");
        Assert.That(world.Reader.Replies, Has.Count.EqualTo(2));

        ActiveReadReplyRecord dropped = world.Inject(EcuA, "410C0FA0");

        Assert.That(dropped.Disposition, Is.EqualTo(ActiveReadReplyDisposition.DroppedAtCapacity));
        Assert.That(world.Reader.Replies, Has.Count.EqualTo(2), "a dropped reply is counted, not stored");
        Assert.That(world.Reader.DroppedReplyCount, Is.EqualTo(1));
        Assert.That(world.Reader.GetExchange(2).Status, Is.EqualTo(ActiveReadExchangeStatus.Pending), "a dropped reply is never evidence");
        Assert.That(world.Reader.IsComplete, Is.False);

        world.Clock.Advance(Deadline + QuietPeriod);
        ActiveReadBeginResult refused = world.Reader.TryBegin(Coolant, EcuA, Deadline);
        Assert.That(refused.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.CapacityExhausted));
    }

    [Test]
    public void RefusalCapacityDropsTheLogEntryButStillReturnsTheRefusal()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm), limits: new ActiveReadLimits { MaxRefusals = 2 });

        for (int i = 0; i < 3; i++)
        {
            ActiveReadBeginResult result = world.Reader.TryBegin(Discovery, ResponderId.Unknown, Deadline);
            Assert.That(result.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.UnknownResponder));
        }

        Assert.That(world.Reader.Refusals, Has.Count.EqualTo(2));
        Assert.That(world.Reader.DroppedRefusalCount, Is.EqualTo(1));
        Assert.That(world.Reader.IsComplete, Is.False);
    }

    [Test]
    public void ResponderOutboxCapacityRefusesTheWholeRequestAndQueuesNothing()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D]),
            b: Ecu(EcuB, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D]),
            outboxCapacity: 2);
        world.Discover(EcuA);
        world.BeginOk(EngineSpeed, EcuA);
        world.Clock.Advance(Deadline + QuietPeriod);
        world.Reader.Poll();
        int accepted = world.Responder.AcceptedCount;

        // The two replies to the RPM request were never drained, so the outbox is full.
        ActiveReadBeginResult refused = world.Reader.TryBegin(Coolant, EcuA, Deadline);

        Assert.That(refused.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.CapacityExhausted));
        Assert.That(world.Responder.AcceptedCount, Is.EqualTo(accepted));
        Assert.That(world.Responder.DrainReplies(), Has.Length.EqualTo(2), "nothing was queued by the refused request");
        Assert.That(world.Reader.CapacityRefusalCount, Is.EqualTo(1));
        Assert.That(world.Reader.IsComplete, Is.False);
    }

    [Test]
    public void LedgerSourceCapacityKeepsCountsButFlagsTheLostProvenance()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]),
            ledgerMaxSourceReplies: 2);
        world.Discover(EcuA);
        world.Cycle(EngineSpeed, EcuA);
        Assert.That(world.Ledger.IsComplete, Is.True);

        world.Cycle(EngineSpeed, EcuA);

        Assert.That(world.Positives(EcuA, 0x0C), Is.EqualTo(2), "the count is exact");
        Assert.That(world.Ledger.GetSourceReplies(EcuA, 0x01, 0x0C), Has.Length.EqualTo(2), "provenance stops at the capacity");
        Assert.That(world.Ledger.DroppedSourceReplyCount, Is.EqualTo(1));
        Assert.That(world.Ledger.IsComplete, Is.False);
        Assert.That(world.Reader.IsComplete, Is.False);
    }

    [Test]
    public void LedgerEntryCapacityDropsWholeDeclarationsAndFlagsThem()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm),
            b: Ecu(EcuB, BitmapCoolantAndRpm),
            ledgerMaxEntries: 40);
        world.Discover(EcuA);

        world.Discover(EcuB);

        Assert.That(world.Ledger.Declared(EcuA, 0x01, 0x0C), Is.True);
        Assert.That(world.Ledger.Declared(EcuB, 0x01, 0x0C), Is.Null, "a declaration is stored whole or not at all");
        Assert.That(world.Ledger.DroppedEntryCount, Is.EqualTo(1));
        Assert.That(world.Reader.IsComplete, Is.False);
    }

    [Test]
    public void LoggedReplyBytesAreBoundedAndSayWhatWasLeftOut()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm), limits: new ActiveReadLimits { MaxLoggedReplyBytes = 4 });

        ActiveReadReplyRecord record = world.Inject(EcuA, "410C0FA0AABBCCDD");

        Assert.That(record.RawHex, Does.StartWith("410C0FA0"));
        Assert.That(record.RawHex, Does.Contain("+4 bytes"));
        Assert.That(record.RawHex, Does.Not.Contain("AABB"));
    }

    // ---- 14.5 After a timeout the key is poisoned until an explicit resynchronise ----

    [Test]
    public void LateReplyAtAnyDelayNeverCompletesALaterRequestForTheSamePid()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D]));
        world.Discover(EcuA);
        ActiveReadExchange first = world.BeginOk(EngineSpeed, EcuA);
        ImmutableArray<SyntheticReply> held = world.Responder.DrainReplies();
        world.Clock.Advance(Deadline);
        world.Reader.Poll();
        Assert.That(world.Reader.GetExchange(first.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Timeout));

        // Far longer than any quiet period: no duration is taken as proof that the old reply is gone.
        world.Clock.Advance(TimeSpan.FromHours(1));
        ActiveReadBeginResult again = world.Reader.TryBegin(EngineSpeed, EcuA, Deadline);
        Assert.That(again.Exchange, Is.Null);
        Assert.That(again.Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.PoisonedAfterTimeout));
        Assert.That(again.Refusal.Detail, Does.Contain($"#{first.Sequence}").And.Contain("Resynchronise"));

        ActiveReadReplyRecord stale = world.Reader.Receive(held.Single());
        Assert.That(stale.Disposition, Is.EqualTo(ActiveReadReplyDisposition.AmbiguousAfterTimeout));
        Assert.That(stale.ExchangeSequence, Is.Null);
        Assert.That(world.Positives(EcuA, 0x0C), Is.Zero, "an ambiguous reply is never evidence");

        // Other PIDs of the same ECU are not poisoned.
        Assert.That(world.Reader.TryBegin(Coolant, EcuA, Deadline).Exchange, Is.Not.Null);
    }

    [Test]
    public void ResynchroniseStartsANewEpochAndLiftsThePoison()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]));
        world.Discover(EcuA);
        ActiveReadExchange first = world.BeginOk(EngineSpeed, EcuA);
        world.Responder.DrainReplies();
        world.Clock.Advance(Deadline);
        world.Reader.Poll();
        long epochBefore = world.Reader.Epoch;
        world.Clock.Advance(QuietPeriod);

        Assert.That(world.Reader.Resynchronise(), Is.True);

        Assert.That(world.Reader.Epoch, Is.EqualTo(epochBefore + 1));
        ActiveReadExchange second = world.BeginOk(EngineSpeed, EcuA);
        Assert.That(second.Epoch, Is.EqualTo(epochBefore + 1));
        Assert.That(first.Epoch, Is.EqualTo(epochBefore));
        world.DeliverAll();
        Assert.That(world.Reader.GetExchange(second.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));
    }

    [Test]
    public void ResynchroniseIsRefusedWhileARequestIsOutstanding()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]));
        world.Discover(EcuA);
        world.BeginOk(EngineSpeed, EcuA);
        long epoch = world.Reader.Epoch;

        Assert.That(world.Reader.Resynchronise(), Is.False);
        Assert.That(world.Reader.Epoch, Is.EqualTo(epoch));
    }

    [Test]
    public void StaleReplyFromAPoisonedEcuIsAmbiguousEvenWhenAnotherEcuIsTheTarget()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)),
            b: Ecu(EcuB, BitmapCoolantAndRpm, rpm: [0x12, 0x34]));
        world.Discover(EcuA);
        world.Discover(EcuB);
        world.BeginOk(EngineSpeed, EcuA);
        world.Clock.Advance(Deadline);
        world.Reader.Poll();
        world.Clock.Advance(QuietPeriod);

        ActiveReadExchange toB = world.BeginOk(EngineSpeed, EcuB);
        ActiveReadReplyRecord fromA = world.Inject(EcuA, "410C0FA0");

        Assert.That(fromA.Disposition, Is.EqualTo(ActiveReadReplyDisposition.AmbiguousAfterTimeout), "it could be the stale answer to the first request");
        Assert.That(world.Positives(EcuA, 0x0C), Is.Zero);

        world.Inject(EcuB, "410C1234");
        Assert.That(world.Reader.GetExchange(toB.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));
    }

    [Test]
    public void NegativeReplyFromAPoisonedEcuIsAmbiguousBecauseItNamesNoPid()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);
        world.BeginOk(EngineSpeed, EcuA);
        world.Clock.Advance(Deadline);
        world.Reader.Poll();
        world.Clock.Advance(QuietPeriod);
        ActiveReadExchange coolant = world.BeginOk(Coolant, EcuA);

        ActiveReadReplyRecord negative = world.Inject(EcuA, "7F0122");

        Assert.That(negative.Disposition, Is.EqualTo(ActiveReadReplyDisposition.AmbiguousAfterTimeout));
        Assert.That(world.Reader.GetExchange(coolant.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Pending));
    }

    [Test]
    public void QuietPeriodIsConfigurableAndNeverTheProofOfCorrelation()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], coolant: [0x7D]),
            quietPeriod: TimeSpan.Zero);
        world.Discover(EcuA);
        world.BeginOk(EngineSpeed, EcuA);
        world.Responder.DrainReplies();
        world.Clock.Advance(Deadline);
        world.Reader.Poll();

        // No quiet period: a different PID may follow at once.
        Assert.That(world.Reader.TryBegin(Coolant, EcuA, Deadline).Exchange, Is.Not.Null);
        // But the same PID stays refused: correlation rests on the poison, not on a duration.
        world.Clock.Advance(Deadline);
        world.Reader.Poll();
        Assert.That(world.Reader.TryBegin(EngineSpeed, EcuA, Deadline).Refusal!.Reason, Is.EqualTo(ActiveReadRefusalReason.PoisonedAfterTimeout));
    }

    // ---- 14.6 A second reply from the same ECU withdraws the first one's value and evidence ----

    [Test]
    public void SecondReplyFromTheTargetMakesTheExchangeAmbiguousAndWithdrawsItsEvidence()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);
        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        ActiveReadReplyRecord first = world.Inject(EcuA, "410C0FA0");
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));
        Assert.That(world.Positives(EcuA, 0x0C), Is.EqualTo(1));

        world.Clock.Advance(TimeSpan.FromMilliseconds(10));
        ActiveReadReplyRecord second = world.Inject(EcuA, "410C1234");

        Assert.That(second.Disposition, Is.EqualTo(ActiveReadReplyDisposition.DuplicateFromTarget));
        ActiveReadExchange done = world.Reader.GetExchange(exchange.Sequence);
        Assert.That(done.Status, Is.EqualTo(ActiveReadExchangeStatus.Ambiguous));
        Assert.That(done.Measurement, Is.Null, "the value is withdrawn");
        Assert.That(done.FailureReason, Does.Contain("second reply"));
        Assert.That(world.Positives(EcuA, 0x0C), Is.Zero, "the evidence is withdrawn");
        Assert.That(world.Ledger.GetSourceReplies(EcuA, 0x01, 0x0C), Does.Not.Contain(first.ArrivalOrder));
        Assert.That(world.Failures(EcuA, 0x0C), Is.Zero, "ambiguity is not a failure of the ECU");

        world.Inject(EcuA, "410C0FA0");
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Ambiguous), "a third reply cannot restore it");
        Assert.That(world.Positives(EcuA, 0x0C), Is.Zero);
    }

    [Test]
    public void SecondBitmapReplyFromTheTargetWithdrawsItsDeclaration()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm));
        ActiveReadExchange exchange = world.BeginOk(Discovery, EcuA);
        world.Inject(EcuA, "4100" + BitmapCoolantAndRpm.ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
        Assert.That(world.Ledger.Declared(EcuA, 0x01, 0x0C), Is.True);

        world.Inject(EcuA, "41008000" + "0000");

        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Ambiguous));
        Assert.That(world.Reader.GetExchange(exchange.Sequence).SupportBitmap, Is.Null);
        Assert.That(world.Ledger.Declared(EcuA, 0x01, 0x0C), Is.Null, "support must be read again; it is not guessed");
        Assert.That(world.Ledger.Declared(EcuA, 0x01, 0x05), Is.Null);
    }

    [Test]
    public void ValidSecondReplyAfterAMalformedFirstIsStillAmbiguous()
    {
        var world = World.Create(a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0], faults: Fault(0x0C, SyntheticEcuFault.Silent)));
        world.Discover(EcuA);
        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        world.Inject(EcuA, "410C0F");
        Assert.That(world.Failures(EcuA, 0x0C), Is.EqualTo(1));

        world.Inject(EcuA, "410C0FA0");

        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.Ambiguous));
        Assert.That(world.Failures(EcuA, 0x0C), Is.Zero);
        Assert.That(world.Positives(EcuA, 0x0C), Is.Zero);
    }

    [Test]
    public void SecondReplyFromAnotherEcuWithdrawsThatEcusEvidenceOnly()
    {
        var world = World.Create(
            a: Ecu(EcuA, BitmapCoolantAndRpm, rpm: [0x0F, 0xA0]),
            b: Ecu(EcuB, BitmapCoolantAndRpm, rpm: [0x12, 0x34]));
        world.Discover(EcuA);
        world.Discover(EcuB);
        ActiveReadExchange exchange = world.BeginOk(EngineSpeed, EcuA);
        world.DeliverAll();
        Assert.That(world.Positives(EcuB, 0x0C), Is.EqualTo(1));

        ActiveReadReplyRecord again = world.Inject(EcuB, "410C1234");

        Assert.That(again.Disposition, Is.EqualTo(ActiveReadReplyDisposition.DuplicateFromResponder));
        Assert.That(world.Positives(EcuB, 0x0C), Is.Zero);
        Assert.That(world.Positives(EcuA, 0x0C), Is.EqualTo(1), "the target's own single reply stands");
        Assert.That(world.Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));
    }

    private static SyntheticEcu Ecu(
        ResponderId id,
        uint bitmap,
        byte[]? rpm = null,
        byte[]? coolant = null,
        ImmutableDictionary<byte, SyntheticEcuFault>? faults = null)
    {
        ImmutableDictionary<byte, ImmutableArray<byte>>.Builder data = ImmutableDictionary.CreateBuilder<byte, ImmutableArray<byte>>();
        if (rpm is not null)
        {
            data[0x0C] = [.. rpm];
        }

        if (coolant is not null)
        {
            data[0x05] = [.. coolant];
        }

        return new SyntheticEcu(id, bitmap, data.ToImmutable(), faults ?? ImmutableDictionary<byte, SyntheticEcuFault>.Empty);
    }

    private static ImmutableDictionary<byte, SyntheticEcuFault> Fault(byte pid, SyntheticEcuFault fault) =>
        ImmutableDictionary<byte, SyntheticEcuFault>.Empty.Add(pid, fault);

    private sealed record World(
        ManualElmClock Clock,
        SyntheticDiagnosticResponder Responder,
        ActiveReadCapabilityLedger Ledger,
        SingleRequestDiagnosticReader Reader)
    {
        public static World Create(
            SyntheticEcu a,
            SyntheticEcu? b = null,
            ActiveReadAllowlist? hostAllowlist = null,
            ActiveReadAllowlist? deviceAllowlist = null,
            ActiveReadLimits? limits = null,
            int outboxCapacity = 256,
            int ledgerMaxEntries = 4096,
            int ledgerMaxSourceReplies = 64,
            TimeSpan? quietPeriod = null)
        {
            var clock = new ManualElmClock();
            SyntheticEcu[] ecus = b is null ? [a] : [a, b];
            var responder = new SyntheticDiagnosticResponder(deviceAllowlist ?? ActiveReadAllowlist.SingleFrameMode01("device"), ecus, outboxCapacity);
            var ledger = new ActiveReadCapabilityLedger(ledgerMaxEntries, ledgerMaxSourceReplies);
            var validator = new ActiveReadPlanValidator(hostAllowlist ?? ActiveReadAllowlist.SingleFrameMode01("host"), TimeSpan.FromSeconds(1));
            var reader = new SingleRequestDiagnosticReader(clock, validator, responder, ledger, quietPeriod ?? QuietPeriod, limits);
            return new World(clock, responder, ledger, reader);
        }

        /// <summary>One full poll: request, deliver every queued reply, then let the response window close.</summary>
        public ActiveReadExchange Cycle(ActiveReadOperation operation, ResponderId target)
        {
            ActiveReadExchange exchange = BeginOk(operation, target);
            DeliverAll();
            Clock.Advance(Deadline);
            Reader.Poll();
            return Reader.GetExchange(exchange.Sequence);
        }

        /// <summary>Delivers one hand-made reply from the named responder.</summary>
        public ActiveReadReplyRecord Inject(ResponderId from, string hex) =>
            Reader.Receive(new SyntheticReply(from, [.. Convert.FromHexString(hex)]));

        public int Positives(ResponderId responder, byte pid) =>
            Ledger.BuildView(0x01, pid, FailThreshold).PerResponder.SingleOrDefault(c => c.Responder == responder)?.Positives ?? 0;

        public int Failures(ResponderId responder, byte pid) =>
            Ledger.BuildView(0x01, pid, FailThreshold).PerResponder.SingleOrDefault(c => c.Responder == responder)?.ConsecutiveFailures ?? 0;

        public ActiveReadExchange BeginOk(ActiveReadOperation operation, ResponderId target)
        {
            ActiveReadBeginResult result = Reader.TryBegin(operation, target, Deadline);
            Assert.That(result.Refusal, Is.Null, result.Refusal?.Detail);
            return result.Exchange!;
        }

        public ImmutableArray<ActiveReadReplyRecord> DeliverAll() =>
            [.. Responder.DrainReplies().Select(Reader.Receive)];

        /// <summary>Reads the target's support bitmap, dropping replies from other ECUs so each test controls evidence.</summary>
        public void Discover(ResponderId target)
        {
            ActiveReadExchange exchange = BeginOk(Discovery, target);
            foreach (SyntheticReply reply in Responder.DrainReplies().Where(r => r.From == target))
            {
                Reader.Receive(reply);
            }

            Assert.That(Reader.GetExchange(exchange.Sequence).Status, Is.EqualTo(ActiveReadExchangeStatus.PositiveResponse));
            Assert.That(Reader.GetExchange(exchange.Sequence).SupportBitmap, Is.Not.Null);

            // Let the response window close so the next request is not refused as outstanding.
            Clock.Advance(Deadline);
            Reader.Poll();
            Assert.That(Reader.Outstanding, Is.Null);
        }
    }
}
