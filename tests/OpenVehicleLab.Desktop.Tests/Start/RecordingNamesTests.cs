using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Desktop.Start;

namespace OpenVehicleLab.Desktop.Tests.Start;

[TestFixture]
public sealed class RecordingNamesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    [TestCase(EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter, "car-lexus-is250-2011", "Lexus IS250")]
    [TestCase(EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter, "car-something-else", "Car")]
    [TestCase(EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter, "bench-pretend-car", "Desk test")]
    [TestCase(EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter, null, "Recording")]
    [TestCase(EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, "car-lexus-is250-2011", "Demo")]
    [TestCase(EvidenceOrigin.Synthetic, AcquisitionMethod.LiveAdapter, null, "Demo")]
    [TestCase(EvidenceOrigin.Physical, AcquisitionMethod.FileImport, "car-lexus-is250-2011", "Imported file")]
    [TestCase(EvidenceOrigin.Unknown, AcquisitionMethod.LiveAdapter, null, "Recording")]
    public void TheNameSaysWhatItReallyIs(EvidenceOrigin origin, AcquisitionMethod method, string? scenario, string what)
    {
        DateTime local = new(2026, 12, 24, 14, 20, 0, DateTimeKind.Local);

        Assert.That(RecordingNames.Name(From(origin, method, scenario), new DateTimeOffset(local), Now), Is.EqualTo($"{what}, 24 Dec, 14:20"));
    }

    [Test]
    public void AnotherYearIsNamed()
    {
        DateTime local = new(2025, 3, 2, 9, 5, 0, DateTimeKind.Local);

        Assert.That(
            RecordingNames.Name(From(EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter, "car-honda-crv-2015"), new DateTimeOffset(local), Now),
            Is.EqualTo("Honda CR-V, 2 Mar 2025, 09:05"));
    }

    [Test]
    public void ListingAFolderThatIsNotThereIsEmpty() =>
        Assert.That(new RecordingList().Read([Path.Combine(Path.GetTempPath(), "ovl-no-such-folder"), null], Now), Is.Empty);

    private static Provenance From(EvidenceOrigin origin, AcquisitionMethod method, string? scenario) =>
        new(origin, method, ProvenanceVerification.Unverified, "test", "1", scenarioId: scenario);
}
