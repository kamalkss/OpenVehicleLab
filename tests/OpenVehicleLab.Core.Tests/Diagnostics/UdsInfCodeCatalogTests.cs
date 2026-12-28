using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CheckUp;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Toyota detail codes that public pages explain. The recording is invented.</summary>
[TestFixture]
public sealed partial class UdsInfCodeCatalogTests
{
    [TestCase("P0AA6", "526", "general")]
    [TestCase("P0AA6", "611", "air conditioning compressor")]
    [TestCase("P0AA6", "612", "battery")]
    [TestCase("P0AA6", "613", "motor")]
    [TestCase("P0AA6", "614", "inverter")]
    public void AKnownDetailCodeHasPlainWords(string code, string inf, string word)
    {
        string? words = UdsInfCodeCatalog.Describe(code, inf);

        Assert.That(words, Does.Contain(word));
        Assert.That(ValueWithUnit().IsMatch(words!), Is.False);
    }

    [TestCase("P0AA6", "999")]
    [TestCase("P0AA6", "12")]
    [TestCase("P0A80", "612")]
    public void AnUnknownDetailCodeGetsNoWords(string code, string inf) => Assert.That(UdsInfCodeCatalog.Describe(code, inf), Is.Null);

    [TestCase("612", "612 — Isolation fault in the high-voltage battery area")]
    [TestCase("999", "999")]
    public void TheCheckUpShowsTheWordsBesideTheNumber(string inf, string shown)
    {
        DiagnosticEvidenceReference evidence = new("s", 2, 1, 2, 2, "7E8", "5906", false);
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, [], [new DiagnosticResponseEnvelope("7E8", 3, "43010AA6")], sessionId: "s");
        report = report with
        {
            DtcRecords = [new UdsDtcRecord("7E8", 0x06, "P0AA6", DtcNamespace.SaeJ2012Standard, 0x09, 0x10, [], evidence) { InfCode = inf }],
        };

        CheckUpItem fault = CheckUpBuilder.Build(report, "synthetic", "Complete").Sections.Single(static s => s.Topic == CheckUpTopic.Faults).Items.Single();

        Assert.That(fault.Rows.Single(static r => r.Name == "Detail code (INF)").Value, Is.EqualTo(shown));
    }

    [GeneratedRegex(@"\d\s?(V|volts?|ohms?|Ω|%)\b")]
    private static partial Regex ValueWithUnit();
}
