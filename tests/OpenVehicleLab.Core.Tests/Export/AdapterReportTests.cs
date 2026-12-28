using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Core.Tests.Export;

[TestFixture]
public sealed class AdapterReportTests
{
    private const string Address = "0A1B2C3D4E5F";

    [Test]
    public void ItSaysWhatWasMeasured()
    {
        string text = Full().Write(includeName: true);
        Assert.That(text, Does.Contain("Bluetooth LE").And.Contain("service FFF0").And.Contain("ELM327 v1.5").And.Contain("12.6 V")
            .And.Contain("OBDII").And.Contain("ATZ 800 ms").And.Contain("5.5 answers per second")
            .And.Contain("Typical reply: 100 ms").And.Contain("Slowest reply: 900 ms")
            .And.Contain("No data: 2").And.Contain("Damaged: 1").And.Contain("Refused by the car: 3").And.Contain("connection was lost"));
    }

    [Test]
    public void TheNameIsLeftOutUnlessThePersonIncludesIt()
    {
        Assert.That(Full().Write(includeName: false), Does.Not.Contain("OBDII").And.Contain("Name: left out"));
    }

    [Test]
    public void AnEmptyReportSaysWhatDidNotHappen()
    {
        string text = new AdapterReport { App = "1", System = "Windows" }.Write(includeName: false);
        Assert.That(text, Does.Contain("The adapter was not checked").And.Contain("The car was not read").And.Contain("none"));
    }

    [Test]
    public void PrivateDataNeverAppears()
    {
        AdapterReport report = Full() with
        {
            Name = $"OBDII {Address}\r\nFAKE LINE",
            Claim = $"ELM327 v1.5 SN{Address}",
            Chip = "Owner's secret adapter",
            Search = [@"USB: C:\Users\someone\my folder\x.json could not be read"],
            Problems =
            [
                new("Check", $@"Device BTHLE\DEV_{Address}\7&1 is gone. Error 0x80070005", "Try again."),
                new("Check", "Address 0A:1B:2C:3D:4E:5F is busy", null),
                new("Check", @"Not opened: 'C:\Users\someone\my folder\open.json' is damaged.", null),
                new("Check", @"USB\VID_0403&PID_6001\SYNTHFT1 has gone; see \\server\share\x", null),
                new("Check", "The recording car-20261223-132037-031f35 was not saved", null),
            ],
        };
        string text = report.Write(includeName: true);
        foreach (string secret in new[] { Address, "4E:5F", "someone", "my folder", "SYNTHFT1", "BTHLE", "server", "secret", "car-2026", "\nFAKE" })
        {
            Assert.That(text, Does.Not.Contain(secret), text);
        }

        Assert.That(text, Does.Contain("0x80070005").And.Contain("is gone").And.Contain("Try again."), "what helps stays");
    }

    [TestCase("ELM327 v1.5", "ELM327 v1.5")]
    [TestCase("ELM327v2.1", "ELM327v2.1")]
    [TestCase("STN1110 v4.0.2", "STN1110 v4.0.2")]
    [TestCase("OBDLink MX+ r3.1", "OBDLink MX+ r3.1")]
    [TestCase("ELM327 SN12345678", "ELM327")]
    [TestCase("ELM327SN123", "an unusual answer, left out")]
    [TestCase("STNSECRET", "an unusual answer, left out")]
    [TestCase("", "an unusual answer, left out")]
    [TestCase(null, "not available")]
    public void OnlyAKnownChipAndItsVersionAreRepeated(string? claim, string expected) =>
        Assert.That((Full() with { Claim = claim }).Write(false).ReplaceLineEndings("\n"), Does.Contain($"It calls itself: {expected}\n"));

    [TestCase(@"The adapter's file C:\Users\my name\a b.txt is bad", "The adapter's file [left out]")]
    [TestCase(@"Cannot open ""C:\Users\my name\a.txt"" now", "Cannot open [left out] now")]
    [TestCase(@"\\pc\share is away", "[left out] is away")]
    [TestCase(@"\", "[left out]")]
    [TestCase("Error 0x800710DF on COM5 after 9.5 s", "Error 0x800710DF on COM5 after 9.5 s")]
    [TestCase("0a-1b-2c-3d-4e-5f left", "[left out] left")]
    public void ReasonsKeepWhatHelps(string reason, string expected) =>
        Assert.That((Full() with { Problems = [new("Step", reason, null)] }).Write(false).ReplaceLineEndings("\n"), Does.Contain($"Step: {expected}\n"));

    [Test]
    public async Task ItIsPartOfTheReportFolderOnlyWhenThereIsOne()
    {
        string parent = Directory.CreateTempSubdirectory("ovl-adapter-report-").FullName;
        try
        {
            SessionReport session = await EmptySessionAsync();
            string without = await SessionReportFolder.WriteAsync(session, parent);
            string with = await SessionReportFolder.WriteAsync(session, parent, "the adapter");
            Assert.That(File.Exists(Path.Combine(without, SessionReportFolder.AdapterFileName)), Is.False);
            Assert.That(await File.ReadAllTextAsync(Path.Combine(with, SessionReportFolder.AdapterFileName)), Is.EqualTo("the adapter"));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    private static Task<SessionReport> EmptySessionAsync() =>
        Task.FromResult(new SessionReport(
            OfflineDiagnosticInvestigator.Investigate(null, null, null), new Dictionary<byte, bool>(), "synthetic", "Complete", DateTimeOffset.UnixEpoch));

    private static AdapterReport Full() => new()
    {
        App = "1.0",
        System = "Windows",
        Search = ["Bluetooth LE: 1 found"],
        Connection = "Bluetooth LE",
        Detail = "service FFF0",
        Name = "OBDII",
        Claim = "ELM327 v1.5",
        Volts = 12.6,
        AutomaticTiming = true,
        Check = new ElmLinkStatistics(
            new ElmReplyGroup(1, [new(ElmReplyKind.Answered, 1)], 800, 800), ElmReplyGroup.Empty, [new("ATZ", 800)], null, false),
        Reading = new ElmLinkStatistics(
            ElmReplyGroup.Empty,
            new ElmReplyGroup(60, [new(ElmReplyKind.Answered, 54), new(ElmReplyKind.NoData, 2), new(ElmReplyKind.Damaged, 1), new(ElmReplyKind.Refused, 3)], 100, 900),
            [],
            5.5,
            true),
    };
}
