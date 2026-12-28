using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-53: a fault code gets a sourced explanation, or a plain statement that there is none.</summary>
[TestFixture]
public sealed class FaultExplanationTests
{
    [Test]
    public void EveryStoredExplanationNamesASource()
    {
        Assert.That(DiagnosticKnowledgeBase.All, Has.All.Matches<DiagnosticKnowledgeEntry>(
            static e => e.References.Length > 0 && e.References.All(static r => r.Publisher.Length > 0 && r.DocumentOrUrl.Length > 0)));
    }

    [Test]
    public void AKnownCodeHasItsTitleAndSources()
    {
        FaultExplanation explanation = Explain("P0171", DtcNamespace.SaeJ2012Standard);

        Assert.That(explanation.Title, Is.EqualTo(DiagnosticKnowledgeBase.All.Single(static e => e.Code == "P0171").Title));
        Assert.That(explanation.Source, Does.StartWith("Delaware Division of Motor Vehicles"));
    }

    [TestCase("P0999", DtcNamespace.SaeJ2012Standard, "No explanation is stored for this code")]
    [TestCase("P1135", DtcNamespace.ManufacturerSpecific, "The maker's own code")]
    [TestCase("P3400", DtcNamespace.Reserved, "Code group not recognised")]
    // Even if a maker's code shares its text with a stored one, it must not borrow that meaning.
    [TestCase("P0171", DtcNamespace.ManufacturerSpecific, "The maker's own code")]
    public void OtherCodesSaySoAndHaveNoSource(string code, DtcNamespace space, string expected)
    {
        FaultExplanation explanation = Explain(code, space);

        Assert.That(explanation.Title, Does.StartWith(expected));
        Assert.That(explanation.Source, Is.Null);
    }

    private static FaultExplanation Explain(string code, DtcNamespace space) => DiagnosticKnowledgeBase.Explain(code, space);
}
