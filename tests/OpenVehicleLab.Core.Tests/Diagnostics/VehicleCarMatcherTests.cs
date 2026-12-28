using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CheckUp;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Every module and software number is invented in the style of its supplier.</summary>
[TestFixture]
public sealed class VehicleCarMatcherTests
{
    private static readonly VehicleApplicabilityProfile Lexus = new("lexus", "1", "Lexus", "IS250");
    private static readonly VehicleApplicabilityProfile Honda = new("honda", "1", "Honda", "CR-V");

    private static VehicleFingerprint Car(string width, string calibration, string family) =>
        new(width, [width == "29-bit" ? "18DAF110" : "7E8"], [calibration], [], [], null, "", family, []);

    [Test]
    public void AClearMismatchAsksForConfirmationAndNothingElse()
    {
        string? onToyota = VehicleCarMatcher.Note(Car("11-bit", "89663-00000", "Denso"), Honda);
        string? onHonda = VehicleCarMatcher.Note(Car("29-bit", "37805-XXX-0000", "Keihin"), Lexus);

        Assert.That(onToyota, Does.Contain("Honda").And.Contain("confirm").IgnoreCase);
        Assert.That(onHonda, Does.Contain("Lexus").And.Contain("confirm").IgnoreCase);
    }

    [Test]
    public void AMatchingOrUninformativeRecordingSaysNothing()
    {
        Assert.That(VehicleCarMatcher.Note(Car("11-bit", "89663-00000", "Denso"), Lexus), Is.Null);
        Assert.That(VehicleCarMatcher.Note(Car("29-bit", "37805-XXX-0000", "Keihin"), Honda), Is.Null);
        Assert.That(VehicleCarMatcher.Note(Car("11-bit", "ZZZ", "Unknown"), Honda), Is.Null, "older Hondas use 11-bit");
        Assert.That(VehicleCarMatcher.Note(Car("Unknown", "ZZZ", "Unknown"), VehicleApplicabilityProfile.Unknown), Is.Null);
    }

    [Test]
    public void WithoutAChosenCarAFamilyIsOnlySuggested()
    {
        string? note = VehicleCarMatcher.Note(Car("11-bit", "89663-00000", "Denso"), VehicleApplicabilityProfile.Unknown);

        Assert.That(note, Does.Contain("Toyota or Lexus").And.Contain("Choose"));
    }

    [Test]
    public void TheCheckUpCarriesTheNote()
    {
        // 29-bit answers while a Lexus is chosen.
        var car = new SyntheticRecording { Car = Lexus }.Live(1, 0x05, "18DAF110", 130);

        CheckUpPage page = CheckUpBuilder.Build(car.Report(), "test", "Complete");

        Assert.That(page.Cautions, Has.Some.Contains("Lexus").And.Contains("confirm").IgnoreCase);
    }
}
