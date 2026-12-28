using System.Text.Json;
using NUnit.Framework;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>ovl discover can and ovl discover isotp.</summary>
[TestFixture]
public sealed class DiscoverCliTests : Wave8CliTestBase
{
    [Test]
    public void CanCandidatesAreRankedUnverifiedAndCarryNoFrameBytes()
    {
        string file = Path.Combine(Folder, "can.json");

        (int exit, string output, string error) = Run("discover", "can", "--workspace", Workspace, "--session", SessionId, "--out", file);

        Assert.That(exit, Is.Zero, error);
        Assert.That(output, Does.Contain("candidate_unverified").And.Contain("0x123").And.Contain("obd.engine_speed"));
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(file));
        JsonElement first = json.RootElement.GetProperty("candidates")[0];
        Assert.That(first.GetProperty("status").GetString(), Is.EqualTo("candidate_unverified"));
        Assert.That(first.GetProperty("scale").GetDecimal(), Is.EqualTo(0.25m));
        // 0C80 is the raw value of the first frame: no payload is ever printed or saved.
        Assert.That(output + File.ReadAllText(file), Does.Not.Contain("0C80000000").IgnoreCase.And.Not.Contain("\"data\""));
    }

    [Test]
    public void TheNumberOfCandidatesAndTheFitAreLimited()
    {
        (int exit, string output, _) = Run(
            "discover", "can", "--workspace", Workspace, "--session", SessionId, "--max-candidates", "1", "--min-r2", "0.999");

        Assert.That(exit, Is.Zero);
        Assert.That(output.Split('\n').Count(static line => line.Contains("candidate_unverified", StringComparison.Ordinal)), Is.EqualTo(1));
    }

    [Test]
    public void ServiceReadRepliesAreComparedWithStandardReadings()
    {
        (int exit, string output, string error) = Run("discover", "isotp", "--workspace", Workspace, "--session", SessionId);

        Assert.That(exit, Is.Zero, error);
        Assert.That(output, Does.Contain("7E8").And.Contain("22 1001").And.Contain("candidate_unverified"));
    }

    [TestCase("--min-r2", "1.5")]
    [TestCase("--min-r2", "x")]
    [TestCase("--max-candidates", "0")]
    public void ALimitOutOfRangeIsAUsageError(string option, string value) =>
        Assert.That(Run("discover", "can", "--workspace", Workspace, "--session", SessionId, option, value).Exit, Is.EqualTo(2));

    [Test]
    public void AnUnknownRecordingIsReportedWithoutFolderNames()
    {
        (int exit, _, string error) = Run("discover", "can", "--workspace", Workspace, "--session", "not-there");

        Assert.That(exit, Is.Not.Zero);
        Assert.That(error, Does.Not.Contain(Folder));
    }
}
