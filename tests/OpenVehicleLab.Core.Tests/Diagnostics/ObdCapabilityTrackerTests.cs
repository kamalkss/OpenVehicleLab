using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class ObdCapabilityTrackerTests
{
    [Test]
    public void OutOfOrderMultiRangeBitmapsKeepEcusIsolatedAndPreserveUnknownLaterRanges()
    {
        var tracker = new ObdCapabilityTracker();
        // Record 0x20 range BEFORE 0x00 range on 7E8 (0x33 supported).
        tracker.RecordBitmap("7E8", 0x01, 0x20, 0x00002000u, "412000002000");
        tracker.RecordBitmap("7E8", 0x01, 0x00, 0x081A1001u, "4100081A1001"); // 05,0C,0D,0F,14,20 supported; 10 unsupported
        // Different ECU 7E9 marks 0x10 supported.
        tracker.RecordBitmap("7E9", 0x01, 0x00, 0x00010000u, "410000010000");

        Assert.That(tracker.GetDeclaredAvailability("7E8", 0x01, 0x33), Is.EqualTo(CapabilityAvailability.Supported));
        Assert.That(tracker.GetDeclaredAvailability("7E8", 0x01, 0x14), Is.EqualTo(CapabilityAvailability.Supported));
        Assert.That(tracker.GetDeclaredAvailability("7E8", 0x01, 0x10), Is.EqualTo(CapabilityAvailability.Unsupported));
        // Missing 0x40 range does NOT prove 0x42 is unsupported.
        Assert.That(tracker.GetDeclaredAvailability("7E8", 0x01, 0x42), Is.EqualTo(CapabilityAvailability.Unknown));

        // 7E9 stays independent of 7E8.
        Assert.That(tracker.GetDeclaredAvailability("7E9", 0x01, 0x10), Is.EqualTo(CapabilityAvailability.Supported));
        Assert.That(tracker.GetDeclaredAvailability("7E9", 0x01, 0x05), Is.EqualTo(CapabilityAvailability.Unsupported));

        // Unknown ECU identities never share or merge discovery state.
        tracker.RecordBitmap(null, 0x01, 0x00, 0x08000000u, "410008000000");
        Assert.That(tracker.GetDeclaredAvailability(null, 0x01, 0x05), Is.Null);

        var summaries = tracker.BuildSummaries();
        ObdCapabilitySummary s7e8 = summaries.Single(s => s.SourceEcu == "7E8");
        Assert.That(s7e8.DiscoveredBitmapRanges.ToArray(), Is.EqualTo(new byte[] { 0x00, 0x20 }));
        Assert.That(s7e8.SupportedUndecodedParameters, Does.Contain((byte)0x14));
        Assert.That(s7e8.DiscoveryStatus, Is.EqualTo("Discovered"));
    }

    [Test]
    public void ContradictoryPositiveObservationsAreReportedInBothDiscoveryOrders()
    {
        var tracker1 = new ObdCapabilityTracker();
        tracker1.RecordBitmap("7E8", 0x01, 0x00, 0x08000000u, "410008000000");
        tracker1.RecordPositiveObservation("7E8", 0x01, 0x10);
        Assert.That(tracker1.Conflicts, Has.Count.EqualTo(1));
        Assert.That(tracker1.Conflicts[0].ParameterId, Is.EqualTo((byte)0x10));

        var tracker2 = new ObdCapabilityTracker();
        tracker2.RecordPositiveObservation("7E8", 0x01, 0x10);
        tracker2.RecordBitmap("7E8", 0x01, 0x00, 0x08000000u, "410008000000");
        Assert.That(tracker2.Conflicts, Has.Count.EqualTo(1));
        Assert.That(tracker2.Conflicts[0].ParameterId, Is.EqualTo((byte)0x10));
    }
}
