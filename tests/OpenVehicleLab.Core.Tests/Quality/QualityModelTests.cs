using NUnit.Framework;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Quality;

[TestFixture]
public sealed class QualityModelTests
{
    [Test]
    public void SampleMeasurementSupportsValidZeroAndNegativeWithoutConflatingAbsence()
    {
        var validZero = new SampleMeasurement(
            "synthetic.rpm",
            CapabilityAvailability.Supported,
            SampleValidity.Valid,
            "rpm",
            new FixedPointValue(0, -1)
        );
        var validNeg = new SampleMeasurement(
            "synthetic.temp",
            CapabilityAvailability.Supported,
            SampleValidity.Valid,
            "degC",
            new FixedPointValue(-55, -1)
        );
        var missing = new SampleMeasurement(
            "synthetic.temp",
            CapabilityAvailability.Supported,
            SampleValidity.Missing,
            "degC",
            null
        );
        var invalid = new SampleMeasurement(
            "synthetic.temp",
            CapabilityAvailability.Supported,
            SampleValidity.Invalid,
            "degC",
            null
        );
        var unsupported = new SampleMeasurement(
            "synthetic.oil",
            CapabilityAvailability.Unsupported,
            SampleValidity.Missing,
            null,
            null
        );
        var unknown = new SampleMeasurement(
            "synthetic.oil",
            CapabilityAvailability.Unknown,
            SampleValidity.Missing,
            null,
            null
        );
        var notApplicable = new SampleMeasurement(
            "synthetic.oil",
            CapabilityAvailability.NotApplicable,
            SampleValidity.Missing,
            null,
            null
        );
        Assert.That(validZero.Value, Is.EqualTo(new FixedPointValue(0, -1)));
        Assert.That(validNeg.Value, Is.EqualTo(new FixedPointValue(-55, -1)));
        Assert.That(missing.Value, Is.Null);
        Assert.That(invalid.Value, Is.Null);
        Assert.That(unsupported.Value, Is.Null);
        Assert.That(unknown.Value, Is.Null);
        Assert.That(notApplicable.Value, Is.Null);
    }

    [Test]
    public void SampleMeasurementRejectsInvalidQualityTruthTableCombinations()
    {
        // Valid without a value
        Assert.Throws<ArgumentException>(() =>
            new SampleMeasurement(
                "synthetic.rpm",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                null
            )
        );
        // Missing carrying a numeric sentinel (e.g. 0)
        Assert.Throws<ArgumentException>(() =>
            new SampleMeasurement(
                "synthetic.rpm",
                CapabilityAvailability.Supported,
                SampleValidity.Missing,
                "rpm",
                new FixedPointValue(0, 0)
            )
        );
        // Unsupported carrying a Valid measurement
        Assert.Throws<ArgumentException>(() =>
            new SampleMeasurement(
                "synthetic.rpm",
                CapabilityAvailability.Unsupported,
                SampleValidity.Valid,
                "rpm",
                new FixedPointValue(100, 0)
            )
        );
        // Default uninitialized FixedPointValue
        Assert.Throws<ArgumentException>(() =>
            new SampleMeasurement(
                "synthetic.rpm",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                default(FixedPointValue)
            )
        );
        // Invalid enum values
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SampleMeasurement(
                "synthetic.rpm",
                (CapabilityAvailability)99,
                SampleValidity.Missing,
                null,
                null
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SampleMeasurement(
                "synthetic.rpm",
                CapabilityAvailability.Supported,
                (SampleValidity)99,
                null,
                null
            )
        );
    }

    [Test]
    public void FixedPointValuePreservesDeclaredPrecisionAndRejectsOutOfRangeExponent()
    {
        var a = new FixedPointValue(895, -1);
        var b = new FixedPointValue(8950, -2);
        Assert.That(a, Is.Not.EqualTo(b));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixedPointValue(1, -19));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FixedPointValue(1, 19));
    }
}
