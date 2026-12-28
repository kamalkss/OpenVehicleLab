using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Recording;

[TestFixture]
public sealed class SessionIntegrityRulesTests
{
    [TestCase(QualityKind.KnownGap, true)]
    [TestCase(QualityKind.UnknownGap, true)]
    [TestCase(QualityKind.QueueOverflow, true)]
    [TestCase(QualityKind.ClockReset, false)]
    [TestCase(QualityKind.DuplicateSequence, false)]
    public void IsLossQualityKindClassifiesLossKindsAccurately(QualityKind kind, bool expectedLoss)
    {
        Assert.That(SessionIntegrityRules.IsLossQualityKind(kind), Is.EqualTo(expectedLoss));
    }

    [Test]
    public void AccumulateQualityLossHandlesKnownUnknownOverflowAndLongMaxOverflow()
    {
        var ts = new ClockTimestamp(1, 100);
        long knownLost = 0;
        bool hasUnknown = false;
        bool hasLossEvent = false;

        SessionIntegrityRules.AccumulateQualityLoss(
            new QualityEvent(ts, QualityKind.ClockReset, "source"),
            ref knownLost,
            ref hasUnknown,
            ref hasLossEvent
        );
        Assert.That(knownLost, Is.EqualTo(0L));
        Assert.That(hasUnknown, Is.False);
        Assert.That(hasLossEvent, Is.False);

        SessionIntegrityRules.AccumulateQualityLoss(
            new QualityEvent(ts, QualityKind.DuplicateSequence, "source"),
            ref knownLost,
            ref hasUnknown,
            ref hasLossEvent
        );
        Assert.That(knownLost, Is.EqualTo(0L));
        Assert.That(hasUnknown, Is.False);
        Assert.That(hasLossEvent, Is.False);

        SessionIntegrityRules.AccumulateQualityLoss(
            new QualityEvent(ts, QualityKind.KnownGap, "source", knownCount: 5),
            ref knownLost,
            ref hasUnknown,
            ref hasLossEvent
        );
        Assert.That(knownLost, Is.EqualTo(5L));
        Assert.That(hasUnknown, Is.False);
        Assert.That(hasLossEvent, Is.True);

        SessionIntegrityRules.AccumulateQualityLoss(
            new QualityEvent(ts, QualityKind.QueueOverflow, "ingress", knownCount: 3),
            ref knownLost,
            ref hasUnknown,
            ref hasLossEvent
        );
        Assert.That(knownLost, Is.EqualTo(8L));
        Assert.That(hasUnknown, Is.False);

        SessionIntegrityRules.AccumulateQualityLoss(
            new QualityEvent(ts, QualityKind.QueueOverflow, "ingress", knownCount: null),
            ref knownLost,
            ref hasUnknown,
            ref hasLossEvent
        );
        Assert.That(hasUnknown, Is.True);

        // Overflow saturation when sum exceeds long.MaxValue
        long nearMax = long.MaxValue - 2;
        bool overflowUnknown = false;
        bool overflowLossEvent = false;
        SessionIntegrityRules.AccumulateQualityLoss(
            new QualityEvent(ts, QualityKind.KnownGap, "source", knownCount: 5),
            ref nearMax,
            ref overflowUnknown,
            ref overflowLossEvent
        );
        Assert.That(nearMax, Is.EqualTo(long.MaxValue - 2));
        Assert.That(overflowUnknown, Is.True);
        Assert.That(overflowLossEvent, Is.True);
    }

    [Test]
    public void TryValidateCompletenessReasonsRejectsNullOversizeInvalidAndDuplicates()
    {
        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons([], out string? okErr),
            Is.True
        );
        Assert.That(okErr, Is.Null);

        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons(
                ["UnknownTail", "UncleanShutdown"],
                out _
            ),
            Is.True
        );

        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons(null!, out string? nullListErr),
            Is.False
        );
        Assert.That(nullListErr, Does.Contain("null"));

        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons([null!], out _),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons([""], out _),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons(["  "], out _),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons(["has space!"], out _),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons(
                [new string('a', EvidenceLimits.MaxIdentifierBytes + 1)],
                out _
            ),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons(
                ["UnknownTail", "UnknownTail"],
                out string? dupErr
            ),
            Is.False
        );
        Assert.That(dupErr, Does.Contain("Duplicate"));

        string[] tooMany = Enumerable
            .Range(0, EvidenceLimits.MaxCompletenessReasons + 1)
            .Select(i => $"Reason_{i}")
            .ToArray();
        Assert.That(
            SessionIntegrityRules.TryValidateCompletenessReasons(tooMany, out string? countErr),
            Is.False
        );
        Assert.That(countErr, Does.Contain("exceeds limit"));
    }

    [Test]
    public void TryValidateLifecycleAndCompletenessEnforcesFullTruthTable()
    {
        // Valid combinations
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Created,
                null,
                CompletenessStatus.Incomplete,
                [],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.True
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Recording,
                null,
                CompletenessStatus.Incomplete,
                [],
                hasPersistedLossEvent: true,
                out _
            ),
            Is.True
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Finalized,
                OperationalOutcome.StoppedNormally,
                CompletenessStatus.Complete,
                [],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.True
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Finalized,
                OperationalOutcome.Cancelled,
                CompletenessStatus.Incomplete,
                ["CancelledBeforeEnd"],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.True
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Faulted,
                OperationalOutcome.Crashed,
                CompletenessStatus.Incomplete,
                ["UncleanShutdown", "UnknownTail"],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.True
        );

        // Invalid combinations
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                (RuntimeSessionState)99,
                null,
                CompletenessStatus.Incomplete,
                [],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Recording,
                OperationalOutcome.StoppedNormally,
                CompletenessStatus.Incomplete,
                [],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Recording,
                null,
                CompletenessStatus.Complete,
                [],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Finalized,
                null,
                CompletenessStatus.Incomplete,
                [],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Finalized,
                OperationalOutcome.Cancelled,
                CompletenessStatus.Complete,
                [],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Faulted,
                OperationalOutcome.Faulted,
                CompletenessStatus.Complete,
                [],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Finalized,
                OperationalOutcome.StoppedNormally,
                CompletenessStatus.Complete,
                ["KnownSourceLoss"],
                hasPersistedLossEvent: false,
                out _
            ),
            Is.False
        );
        Assert.That(
            SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                RuntimeSessionState.Finalized,
                OperationalOutcome.StoppedNormally,
                CompletenessStatus.Complete,
                [],
                hasPersistedLossEvent: true,
                out _
            ),
            Is.False
        );
    }
}
