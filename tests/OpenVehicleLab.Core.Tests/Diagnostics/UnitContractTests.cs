using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// F-C1: pins the unit vocabulary contract. Persisted SyntheticSample units are identifier-safe
/// ([A-Za-z0-9._:/-]) and spell percent as "pct"; DecodedDiagnosticMeasurement/OBD catalog display text may spell it "%".
/// </summary>
[TestFixture]
public sealed class UnitContractTests
{
    [Test]
    public void SampleMeasurementRejectsPercentSignAndNamesTheCanonicalSpelling()
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() =>
            new SampleMeasurement(
                "obd.calculated_engine_load",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "%",
                new FixedPointValue(50, 0)))!;

        Assert.That(ex.Message, Does.Contain("pct"));
        Assert.That(ex.ParamName, Is.EqualTo("unit"));
    }

    [Test]
    public void SampleMeasurementAcceptsPctAndPersistedUnitIsPreservedVerbatim()
    {
        var m = new SampleMeasurement(
            "obd.calculated_engine_load",
            CapabilityAvailability.Supported,
            SampleValidity.Valid,
            "pct",
            new FixedPointValue(50, 0));
        Assert.That(m.Unit, Is.EqualTo("pct"));
    }

    [TestCase("%", "pct")]
    [TestCase("pct", "pct")]
    [TestCase("percent", "pct")]
    [TestCase("%/s", "pct/s")]
    public void CsvUnitNormalizationSpellsPercentAsPct(string raw, string expected) =>
        Assert.That(CsvSignalMapper.NormalizeUnit(raw), Is.EqualTo(expected));

    [Test]
    public void EveryObdCatalogUnitNormalizesToSomethingSampleMeasurementAccepts()
    {
        Assert.That(ObdPidCatalog.All, Is.Not.Empty);
        foreach (ObdPidDefinition def in ObdPidCatalog.All)
        {
            string normalized = CsvSignalMapper.NormalizeUnit(def.Unit);
            Assert.DoesNotThrow(
                () => new SampleMeasurement(
                    "x.signal",
                    CapabilityAvailability.Supported,
                    SampleValidity.Valid,
                    normalized,
                    new FixedPointValue(1, 0)),
                $"Catalog unit '{def.Unit}' (PID 0x{def.ParameterId:X2}) normalized to '{normalized}' must be a legal persisted unit.");
        }
    }
}
