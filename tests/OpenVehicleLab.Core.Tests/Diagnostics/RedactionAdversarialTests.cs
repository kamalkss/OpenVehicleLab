using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>F-DG3: adversarial redaction cases for DiagnosticResearchLinkBuilder.SanitizeText (synthetic values only).</summary>
[TestFixture]
public sealed class RedactionAdversarialTests
{
    private const string Vin = "1HGCM82633A004352"; // synthetic 17-char VIN-shaped token

    [TestCase("C:/Users/demo/cap.csv", "demo")]
    [TestCase("c:/Users/demo/cap.csv", "demo")]
    [TestCase("(C:/Users/demo/cap.csv)", "demo")]
    [TestCase("\"C:/Users/demo/cap.csv\"", "demo")]
    [TestCase("path=C:/Users/demo/cap.csv", "demo")]
    [TestCase("file:///C:/Users/demo/cap.csv", "demo")]
    [TestCase("C:\\Users\\demo\\cap.csv", "demo")]
    [TestCase("[C:\\Users\\demo\\cap.csv]", "demo")]
    [TestCase("..\\captures\\run1", "captures")]
    [TestCase("../captures/run1", "captures")]
    [TestCase("./captures/run1", "captures")]
    [TestCase("~/captures/run1", "captures")]
    [TestCase("\\\\fileserver\\share\\notes.txt", "fileserver")]
    [TestCase("/Library/Application/demo.db", "demo")]
    [TestCase("/home/demo/cap.csv", "demo")]
    [TestCase("(/home/demo/cap.csv)", "demo")]
    public void PathLikeTokensAreRedactedWhateverTheWrapping(string path, string secret)
    {
        string sanitized = DiagnosticResearchLinkBuilder.SanitizeText($"see {path} for P0171");

        Assert.That(sanitized, Does.Not.Contain(secret));
        Assert.That(sanitized, Does.Contain("[redacted-path]"));
        Assert.That(sanitized, Does.StartWith("see ").And.EndWith(" for P0171"));
    }

    [Test]
    public void PathWithSpaceStillRedactsTheSeparatorBearingRemainder()
    {
        string sanitized = DiagnosticResearchLinkBuilder.SanitizeText(@"C:\Users\Jane Doe\cap.csv P0171");

        Assert.That(sanitized, Does.Not.Contain("cap.csv"));
        Assert.That(sanitized, Does.Not.Contain("Users"));
        Assert.That(sanitized, Does.Contain("P0171"));
    }

    [TestCase("(" + Vin + ")")]
    [TestCase("[" + Vin + "]")]
    [TestCase("{" + Vin + "}")]
    [TestCase("<" + Vin + ">")]
    [TestCase("VIN:" + Vin)]
    [TestCase("VIN=" + Vin + ";")]
    [TestCase("vin:" + Vin + ".")]
    [TestCase("\"" + Vin + "\",")]
    [TestCase(Vin + ".")]
    [TestCase("(vin:1hgcm82633a004352)")]
    [TestCase("VIN" + Vin)]
    [TestCase("/" + Vin + "/")]
    public void VinTokensAreRedactedWhateverTheWrapping(string token)
    {
        string sanitized = DiagnosticResearchLinkBuilder.SanitizeText($"car {token} P0171");

        Assert.That(sanitized.ToUpperInvariant(), Does.Not.Contain(Vin));
        Assert.That(sanitized, Does.Contain("[redacted-vin]").Or.Contain("[redacted-path]"));
        Assert.That(sanitized, Does.StartWith("car ").And.EndWith(" P0171"));
    }

    [TestCase("P0171")]
    [TestCase("P0171,")]
    [TestCase("obd.calculated_engine_load")]
    [TestCase("UK/EU")]
    [TestCase("A/F")]
    [TestCase("lambda / V")]
    [TestCase("2019 Lexus IS 300h UK")]
    [TestCase("41 0C 0F A0")]
    [TestCase("50%")]
    [TestCase("https://example.com/page")]
    [TestCase("ABCDEFGHJKLMNPRST")] // 17 letters, no digit
    [TestCase("12345678901234567")] // 17 digits, no letter
    [TestCase("1HGCM82633A00435")] // 16
    [TestCase("1HGCM82633A0043521")] // 18
    [TestCase("1HGCM82633A00435O2")] // contains O
    [TestCase("1HGCM82633A00435-2")] // hyphen splits into 16 + 1
    [TestCase("Engine Coolant Temperature (ECT)")]
    public void OrdinaryDiagnosticTextIsNotRedacted(string text) =>
        Assert.That(DiagnosticResearchLinkBuilder.SanitizeText(text), Is.EqualTo(text));

    [Test]
    public void SanitizeTextIsIdempotent()
    {
        string once = DiagnosticResearchLinkBuilder.SanitizeText($"(C:/Users/demo/x.csv) VIN:{Vin} P0171");
        Assert.That(DiagnosticResearchLinkBuilder.SanitizeText(once), Is.EqualTo(once));
    }

    [Test]
    public void SearchUrlNeverCarriesRedactedSecrets()
    {
        string query = DiagnosticResearchLinkBuilder.SanitizeText($"C:/Users/demo/cap.csv ({Vin}) P0171");
        var links = DiagnosticResearchLinkBuilder.BuildLinks(query);
        string url = links.Single(l => l.Url.Contains("duckduckgo", StringComparison.Ordinal)).Url;

        Assert.That(url, Does.Not.Contain("demo"));
        Assert.That(url, Does.Not.Contain(Vin));
    }

    [Test]
    public void SeededFuzzNeverLeaksVinShapedRunsOrBackslashes()
    {
        string[] pieces =
        [
            Vin, "VIN:", "(", ")", "[", "]", "{", "}", "<", ">", "\"", "'", ",", ";", ".", ":", "=", "/", "\\", "C:", "C:/", "C:\\",
            "~/", "../", "..\\", "demo", "P0171", " ", " ", "  ", "\t", "x", "-", "_", "%", "1HGCM82633A00435", "ABC123",
        ];
        var rng = new Random(20261217);
        var vinShaped = new Regex("(?<![A-Za-z0-9])(?=[A-Za-z0-9]{17}(?![A-Za-z0-9]))(?=.*[0-9])(?=.*[A-Za-z])[A-HJ-NPR-Za-z0-9]{17}", RegexOptions.None, TimeSpan.FromSeconds(5));
        for (int i = 0; i < 5_000; i++)
        {
            int n = rng.Next(1, 12);
            string input = string.Concat(Enumerable.Range(0, n).Select(_ => pieces[rng.Next(pieces.Length)]));
            string output = DiagnosticResearchLinkBuilder.SanitizeText(input);

            Assert.That(vinShaped.IsMatch(output), Is.False, $"VIN-shaped run survived: input='{input}' output='{output}'");
            Assert.That(output, Does.Not.Contain('\\'), $"Backslash survived: input='{input}' output='{output}'");
        }
    }
}
