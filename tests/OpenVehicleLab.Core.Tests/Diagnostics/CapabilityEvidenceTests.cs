using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// T08 / T09. The replay test mirrors fixture capability_timing_expected.json, capability_model[0] "multi-ecu-same-parameter":
/// two responders, same PID, and one unknown-responder positive that must not promote a named ECU.
/// </summary>
[TestFixture]
public sealed class CapabilityEvidenceTests
{
    private static readonly string[] ExpectedResponders = ["7E8", "7E9"];

    [Test]
    public void ResponderIdentityIsNormalisedAndUnknownIsNeverNamed()
    {
        Assert.That(new ResponderId(" 7e8 ").Value, Is.EqualTo("7E8"));
        Assert.That(new ResponderId(null).IsUnknown, Is.True);
        Assert.That(new ResponderId("   ").Value, Is.EqualTo(ResponderId.UnknownValue));
        Assert.That(new SignalChannelId(0x01, 0x0C, "rpm", new ResponderId("7e8")), Is.EqualTo(new SignalChannelId(0x01, 0x0C, "rpm", new ResponderId("7E8"))));
    }

    [Test]
    public void TransitionTableMatchesSpecSection6()
    {
        Assert.That(CapabilityEvidenceClassifier.Classify(null, 0, 0, 3), Is.EqualTo(CapabilityEvidenceState.Unknown));
        Assert.That(CapabilityEvidenceClassifier.Classify(true, 0, 0, 3), Is.EqualTo(CapabilityEvidenceState.DeclaredSupported));
        Assert.That(CapabilityEvidenceClassifier.Classify(false, 0, 0, 3), Is.EqualTo(CapabilityEvidenceState.DeclaredUnsupported));
        Assert.That(CapabilityEvidenceClassifier.Classify(false, 1, 0, 3), Is.EqualTo(CapabilityEvidenceState.Conflict));
        Assert.That(CapabilityEvidenceClassifier.Classify(null, 1, 0, 3), Is.EqualTo(CapabilityEvidenceState.Observed));
        Assert.That(CapabilityEvidenceClassifier.Classify(true, 0, 3, 3), Is.EqualTo(CapabilityEvidenceState.Failed));
        Assert.That(CapabilityEvidenceClassifier.Classify(null, 0, 3, 3), Is.EqualTo(CapabilityEvidenceState.Unknown), "NoData is not proof of unsupported");
        Assert.That(() => CapabilityEvidenceClassifier.Classify(true, 0, 0, 0), Throws.InstanceOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void MultiEcuFixtureReplayYieldsPerResponderStates()
    {
        // Replay of the fixture events in order. Bitmaps: 7E8 declares 04,05,0C,0D,11; 7E9 declares 04,05.
        var declared = new Dictionary<(string Ecu, byte Pid), bool>
        {
            [("7E8", 0x04)] = true, [("7E8", 0x05)] = true, [("7E8", 0x0C)] = true, [("7E8", 0x0D)] = true, [("7E8", 0x11)] = true,
            [("7E9", 0x04)] = true, [("7E9", 0x05)] = true,
        };
        var positives = new Dictionary<(string, byte), int>();
        var failures = new Dictionary<(string, byte), int>();
        int unknownPositives = 0;

        (string? ecu, string kind, byte pid)[] events =
        [
            ("7E8", "positive", 0x0C), ("7E9", "positive", 0x0D), (null, "positive", 0x05), ("7E8", "positive", 0x0D),
            ("7E8", "failure", 0x0D), ("7E8", "failure", 0x0D), ("7E8", "failure", 0x0D),
            ("7E8", "failure", 0x11), ("7E8", "failure", 0x11), ("7E8", "failure", 0x11),
        ];
        foreach ((string? ecu, string kind, byte pid) in events)
        {
            if (ecu is null)
            {
                unknownPositives++;
                continue;
            }

            (string, byte) key = (ecu, pid);
            if (kind == "positive")
            {
                positives[key] = positives.GetValueOrDefault(key) + 1;
                failures[key] = 0;
            }
            else
            {
                failures[key] = failures.GetValueOrDefault(key) + 1;
            }
        }

        // Both bitmaps cover PIDs 0x01-0x20 (base 0). A PID in that range that is not listed has its bit clear: declared unsupported.
        string State((string Ecu, byte Pid) k) => CapabilityEvidenceClassifier.Classify(
            declared.TryGetValue(k, out bool d) ? d : (k.Pid is >= 0x01 and <= 0x20 ? false : null),
            positives.GetValueOrDefault(k),
            failures.GetValueOrDefault(k),
            3).ToString();

        Assert.That(State(("7E8", 0x04)), Is.EqualTo("DeclaredSupported"));
        Assert.That(State(("7E8", 0x05)), Is.EqualTo("DeclaredSupported"));
        Assert.That(State(("7E8", 0x0C)), Is.EqualTo("Observed"));
        Assert.That(State(("7E8", 0x0D)), Is.EqualTo("Failed"));
        Assert.That(State(("7E8", 0x11)), Is.EqualTo("Failed"));
        Assert.That(State(("7E9", 0x04)), Is.EqualTo("DeclaredSupported"));
        Assert.That(State(("7E9", 0x05)), Is.EqualTo("DeclaredSupported"));
        Assert.That(State(("7E9", 0x0D)), Is.EqualTo("Conflict"));
        Assert.That(unknownPositives, Is.EqualTo(1), "unknown-responder positive counts only in the unknown bucket");
    }

    [Test]
    public void ParameterViewKeepsPerResponderStatesAndCountsUnknownSeparately()
    {
        // Fixture events for PID 0x05: 7E8 and 7E9 both declare it; one unknown-responder positive.
        ParameterCapabilityView view = ParameterCapabilityView.Build(
            0x01,
            0x05,
            [
                (new ResponderId("7E9"), true, 0, 0),
                (new ResponderId("7E8"), true, 0, 0),
            ],
            unknownResponderPositiveCount: 1,
            failThreshold: 3);

        Assert.That(view.PerResponder.Select(static c => c.Responder.Value), Is.EqualTo(ExpectedResponders));
        Assert.That(view.PerResponder.All(static c => c.State == CapabilityEvidenceState.DeclaredSupported), Is.True);
        Assert.That(view.UnknownResponderPositiveCount, Is.EqualTo(1));
        Assert.That(view.IsMultiResponder, Is.False, "no named responder is Observed, so no multi-responder claim");
    }

    [Test]
    public void TwoObservedRespondersMakeParameterMultiResponder()
    {
        ParameterCapabilityView view = ParameterCapabilityView.Build(
            0x01,
            0x0C,
            [
                (new ResponderId("7E8"), true, 2, 0),
                (new ResponderId("7E9"), null, 1, 0),
            ],
            unknownResponderPositiveCount: 0,
            failThreshold: 3);

        Assert.That(view.PerResponder.Select(static c => c.State), Is.EqualTo(new[]
        {
            CapabilityEvidenceState.Observed, CapabilityEvidenceState.Observed,
        }));
        Assert.That(view.IsMultiResponder, Is.True);
    }
}
