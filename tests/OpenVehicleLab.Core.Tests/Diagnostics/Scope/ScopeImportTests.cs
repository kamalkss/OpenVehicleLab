using System.Globalization;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.Scope;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Scope;

/// <summary>Oscilloscope CSV files and their hand-set alignment. Every file is invented.</summary>
[TestFixture]
public sealed class ScopeImportTests
{
    private const string Pico = "Time,Channel A,Channel B\n(ms),(V),(mV)\n\n-1.000,0.5,10\n0.000,1.25,\n1.000,Inf,-Inf\n2.000,NaN,∞\n3.000,oops,0\n";

    private static ScopeImportResult Import(string text) => ScopeCsvImporter.Parse(Encoding.UTF8.GetBytes(text), "scope.csv");

    private static void Refuse(string text, string reason)
    {
        ScopeImportResult result = Import(text);
        Assert.That(result.Capture, Is.Null);
        Assert.That(result.Problem, Does.Contain(reason).IgnoreCase);
    }

    [Test]
    public void TimesBecomeExactSecondsAndUnitsAreKept()
    {
        ScopeCapture capture = Import(Pico).Capture!;

        Assert.Multiple(() =>
        {
            Assert.That(capture.Channels.Select(static c => c.Name + " " + c.Unit), Is.EqualTo(Expected("Channel A V", "Channel B mV")).AsCollection);
            Assert.That(capture.Seconds, Is.EqualTo(Numbers(-0.001m, 0m, 0.001m, 0.002m, 0.003m)).AsCollection);
            Assert.That(capture.Channels[0].Samples[1], Is.EqualTo(new ScopeSample(SampleValidity.Valid, 1.25m)));
            Assert.That(capture.Channels[1].Samples[0], Is.EqualTo(new ScopeSample(SampleValidity.Valid, 10m)));
        });
    }

    [Test]
    public void ACellWithoutANumberIsNeverZero()
    {
        ScopeCapture capture = Import(Pico).Capture!;
        ScopeSample missing = new(SampleValidity.Missing, null);
        ScopeSample invalid = new(SampleValidity.Invalid, null);

        Assert.That(capture.Channels[1].Samples[1], Is.EqualTo(missing));
        Assert.That(capture.Channels[0].Samples.Skip(2), Is.EqualTo(Enumerable.Repeat(invalid, 3)));
        Assert.That(capture.Channels[1].Samples.Skip(2).Take(2), Is.EqualTo(Enumerable.Repeat(invalid, 2)));
    }

    [TestCase("Time (s),Current (A)\n0.5,2\n", "0.5", "A")]
    [TestCase("Time;Channel A\n(us);(V)\n250;1\n", "0.00025", "V")]
    [TestCase("\"Time (µs)\"\t\"Channel A (V)\"\n1\t1\n", "0.000001", "V")]
    public void OtherExportShapesAreRead(string text, string seconds, string unit)
    {
        ScopeCapture capture = Import(text).Capture!;

        Assert.That(capture.Seconds, Is.EqualTo(Numbers(decimal.Parse(seconds, CultureInfo.InvariantCulture))).AsCollection);
        Assert.That(capture.Channels[0].Unit, Is.EqualTo(unit));
    }

    [Test]
    public void TheCultureOfThePcChangesNothing()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.That(Import(Pico).Capture!.Channels[0].Samples[1].Value, Is.EqualTo(1.25m));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Test]
    public void AFileThatCannotBeTrustedIsRefused()
    {
        Refuse("", "header");
        Refuse("Time,A (V)\n0,1\n", "time unit");
        Refuse("Time (s),A\n0,1\n", "unit");
        Refuse("Time (s),A (bar)\n0,1\n", "unit");
        Refuse("Time (s)\n0\n", "channel");
        Refuse("Time (s)" + string.Concat(Enumerable.Repeat(",A (V)", 9)) + "\n", "8");
        Refuse("Time (s),A (V)\n", "no rows");
        Refuse("Time (s),A (V)\n0,1\n1,5,2\n", "line 3");
        Refuse("Time (s),A (V)\n1,1\n0,1\n", "backwards");
        Refuse("Time (s);A (V)\n0,5;1\n", "line 2");
        Refuse("Time (s),A (V)\n" + string.Concat(Enumerable.Repeat("0,1\n", ScopeCsvImporter.MaxRows + 1)), "200000");
        Assert.That(ScopeCsvImporter.Parse(new byte[ScopeCsvImporter.MaxFileBytes + 1], "x.csv").Capture, Is.Null);
    }

    [Test]
    public void AChannelNameCannotCarryAVehicleNumber()
    {
        ScopeCapture capture = Import("Time (s),1HGCM82633A004352 (V)\n0,1\n").Capture!;

        Assert.That(capture.Channels[0].Name, Does.Not.Contain("HGCM"));
    }

    [Test]
    public void TheOffsetIsTheUsersAndTheWindowSaysItIsNotClockLocked()
    {
        ScopeCapture capture = Import(Pico).Capture!;
        var alignment = new ScopeAlignment(ClockSegmentId: 2, TicksPerSecond: 1_000, OffsetSeconds: 0.5m, AnchorTicks: 10_000);

        ScopeWindow window = ScopeSessionAligner.Extract(capture, alignment, targetTicks: 10_501, secondsBefore: 0.001m, secondsAfter: 0.001m);

        Assert.Multiple(() =>
        {
            Assert.That(window.ClockSegmentId, Is.EqualTo(2));
            Assert.That(window.Rows.Select(static r => r.SessionTicks), Is.EqualTo(Ticks(10_500, 10_501, 10_502)).AsCollection);
            Assert.That(window.Rows[1].Samples[0].Value, Is.Null);
            Assert.That(window.Limitation, Is.EqualTo(
                "Oscilloscope time alignment uses a user-supplied offset and is not hardware-clock locked."));
        });
    }

    [Test]
    public void AnImpossibleAlignmentIsRefused()
    {
        ScopeCapture capture = Import(Pico).Capture!;
        var good = new ScopeAlignment(1, 1_000, 0m);

        Assert.Multiple(() =>
        {
            Assert.That(() => ScopeSessionAligner.Extract(capture, good with { TicksPerSecond = 0 }, 0, 1m, 1m), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => ScopeSessionAligner.Extract(capture, good with { OffsetSeconds = 1e9m }, 0, 1m, 1m), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => ScopeSessionAligner.Extract(capture, good, 0, -1m, 1m), Throws.InstanceOf<ArgumentException>());
        });
    }

    private static string[] Expected(params string[] values) => values;

    private static decimal[] Numbers(params decimal[] values) => values;

    private static long[] Ticks(params long[] values) => values;
}
