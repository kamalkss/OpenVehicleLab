using System.Diagnostics;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-59. A real drive must be analysed to its end, and quickly enough to use.</summary>
[TestFixture]
public sealed class FullLengthRecordingTests
{
    /// <summary>Ten replies a second. Coolant rises 0.1 degC a second, one step at a time, until it is hot.</summary>
    private static SyntheticRecording Drive(int replies)
    {
        var car = new SyntheticRecording();
        for (int i = 0; i < replies; i++)
        {
            double t = i / 10d;
            byte wave = (byte)(i / 10 % 40);
            _ = (i % 10) switch
            {
                0 => car.Live(t, 0x0C, (byte)(0x0C + (wave / 4)), 0x80),
                1 => car.Live(t, 0x05, (byte)Math.Min(60 + (i / 100), 130)),
                2 => car.Live(t, 0x06, (byte)(0x78 + (wave / 8))),
                3 => car.Live(t, 0x07, 0x82),
                4 => car.Live(t, 0x08, (byte)(0x78 + (wave / 8))),
                5 => car.Live(t, 0x09, 0x82),
                6 => car.Live(t, 0x42, 0x37, wave),
                7 => car.Live(t, 0x10, 0x01, wave),
                8 => car.Live(t, 0x0F, 0x41),
                _ => car.Live(t, 0x0B, (byte)(30 + wave)),
            };
        }

        return car;
    }

    [Test]
    public void TwoThousandRepliesAreAnalysedToTheEnd()
    {
        DiagnosticInvestigationReport report = Drive(2_000).Report();

        Assert.That((report.IsPartialAnalysis, report.PartialAnalysisReason), Is.EqualTo((false, (string?)null)));
        Assert.That(report.ObservedRawResponses, Has.Length.EqualTo(2_000));

        // Coolant goes from 20 degC at 0.1 s to 39 degC at 199.1 s: 19 * 60 / 199 = 5.7286 degC a minute.
        DerivedSignalSample rate = report.DerivedSignals!.Samples.Single(s => s.SignalId == DerivedSignalCatalog.CoolantWarmupRate);
        Assert.That(rate.Value, Is.EqualTo(5.7286m));
        Assert.That(rate.InputEvidenceReferences.Take(2).Select(r => r.AppendIndex), Is.EqualTo(new long?[] { 2, 1_992 }));
    }

    /// <summary>
    /// The time limit is generous on purpose. It only catches work that grows with the square of the recording, which
    /// takes minutes at this size.
    /// </summary>
    [TestCase(EvidenceOrigin.Physical)]
    [TestCase(EvidenceOrigin.Synthetic)]
    public void TheLongestRecordingIsAnalysedInReasonableTime(EvidenceOrigin origin)
    {
        SyntheticRecording car = Drive(OfflineDiagnosticInvestigator.MaxResponseEnvelopes);
        var watch = Stopwatch.StartNew();
        DiagnosticInvestigationReport report = car.Report(origin);
        DiagnosticSensorCatalogBuilder.Build(report);

        TestContext.Out.WriteLine($"{watch.ElapsedMilliseconds} ms");
        Assert.That(OfflineDiagnosticInvestigator.MaxResponseEnvelopes, Is.EqualTo(25_000));
        Assert.That(report.IsPartialAnalysis, Is.False);
        Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(30)));
    }
}
