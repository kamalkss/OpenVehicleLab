using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Wideband sensors, definition signals and the odometer in the comparison. Every value is invented.</summary>
[TestFixture]
public sealed class BaselineExpansionTests
{
    /// <summary>Warm idle, standing still, with one wideband sensor, the odometer and two values of the invented hybrid definition.</summary>
    private static BaselineSessionSnapshot Recording(string id, int day, ushort lambda, int pack, byte odometer, int level = 2)
    {
        var car = new SyntheticRecording { HvLevel = level };
        for (int i = 0; i < 4; i++)
        {
            car.Live(i, 0x0C, 0x0C, 0x80).Live(i + 0.1, 0x05, (byte)(130 + day)).Live(i + 0.2, 0x0D, 0)
                .Live(i + 0.3, 0x24, (byte)(lambda >> 8), (byte)lambda, 0x60, 0x00).Live(i + 0.4, 0xA6, 0, 0, 0, odometer)
                .Hv(i + 0.5, SyntheticRecording.PackVolts, pack);
        }

        return new(id, new DateTimeOffset(2026, 6, day, 0, 0, 0, TimeSpan.Zero), EvidenceOrigin.Synthetic, "car", IsUserDesignatedHealthy: true,
            "esp32", [], car.Report(EvidenceOrigin.Synthetic));
    }

    private static BaselineComparisonResult Compare(int level = 2)
    {
        ImmutableArray<BaselineSessionSnapshot> healthy = [.. Enumerable.Range(1, 3).Select(i => Recording($"h{i}", i, 0x8000, 2000 + i, (byte)i, level))];
        return BaselineComparator.Compare(Recording("today", 9, 0x9000, 1500, 200, level), healthy);
    }

    [Test]
    public void WidebandSensorsAndDefinitionSignalsAreComparedPerModuleAndRegime()
    {
        BaselineComparisonResult result = Compare();

        SignalDriftResult lambda = result.Comparisons.Single(c => c.SignalId == "ovl.obd.o2_afr");
        SignalDriftResult pack = result.Comparisons.Single(c => c.SignalId == "hv.pack_voltage");
        Assert.That((lambda.Assessment, pack.Assessment), Is.EqualTo((DriftAssessment.OutsideBaselineBand, DriftAssessment.OutsideBaselineBand)));
    }

    [Test]
    public void TheOdometerIsShownButNeverJudged()
    {
        SignalDriftResult odometer = Compare().Comparisons.Single(c => c.SignalId == "obd.odometer");

        Assert.That(odometer.Assessment, Is.Not.EqualTo(DriftAssessment.OutsideBaselineBand));
        Assert.That(odometer.Reason, Does.Contain("counts up"));
    }

    [Test]
    public void ALevelZeroDefinitionIsNeverCompared() =>
        Assert.That(Compare(level: 0).Comparisons.Select(static c => c.SignalId), Has.No.Member("hv.pack_voltage"));
}
