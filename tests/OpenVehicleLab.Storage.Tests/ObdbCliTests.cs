using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>ovl obdb import and ovl obdb verify-anchor. The signalset is invented; no OBDb data ships with the app.</summary>
[TestFixture]
public sealed class ObdbCliTests : Wave8CliTestBase
{
    private const string Signalset = """
        {"commands":[
          {"hdr":"7E0","cmd":{"22":"1001"},"signals":[{"id":"RIGHT","name":"Engine speed copy","fmt":{"bix":0,"len":16,"div":4,"unit":"rpm"}}]},
          {"hdr":"7E0","cmd":{"22":"1002"},"signals":[{"id":"UNHEARD","name":"Never recorded","fmt":{"bix":0,"len":16,"unit":"rpm"}}]},
          {"hdr":"7E0","cmd":{"22":"F190"},"signals":[{"id":"NUMBER","fmt":{"bix":0,"len":16,"unit":"rpm"}}]},
          {"hdr":"780","cmd":{"22":"1003"},"signals":[{"id":"AIRBAG","fmt":{"bix":0,"len":8,"unit":"percent"}}]},
          {"hdr":"7E0","cmd":{"2E":"1004"},"signals":[{"id":"WRITE","fmt":{"bix":0,"len":8,"unit":"percent"}}]}
        ]}
        """;

    private string PackPath => Path.Combine(Folder, "pack.v2.json");

    private string PromotedPath => Path.Combine(Folder, "promoted.v2.json");

    private (int Exit, string Output, string Error) Import(string json = Signalset)
    {
        string input = Path.Combine(Folder, "signalset.json");
        File.WriteAllText(input, json);
        return Run("obdb", "import", "--in", input, "--make", "Synthetic", "--model", "Car", "--year", "2011", "--out", PackPath);
    }

    private (int Exit, string Output, string Error) Verify(string signal, string calibration = Wave8RecordingSource.Calibration) =>
        Run("obdb", "verify-anchor", "--pack", PackPath, "--workspace", Workspace, "--session", SessionId,
            "--signal", signal, "--anchor", "obd.engine_speed", "--calid", calibration, "--out", PromotedPath);

    private static VehicleDefinitionPack Load(string path) => VehicleDefinitionLoader.LoadFromFile(path).Pack!;

    [Test]
    public void ImportWritesLevelZeroCandidatesWithAttributionAndSaysWhatWasSkipped()
    {
        (int exit, string output, string error) = Import();

        Assert.That(exit, Is.Zero, error);
        VehicleDefinitionPack pack = Load(PackPath);
        Assert.Multiple(() =>
        {
            Assert.That(pack.FormatVersion, Is.EqualTo("ovl.vehicle-def.v2"));
            Assert.That(pack.Signals.Select(static s => s.Level), Is.All.EqualTo(0));
            Assert.That(pack.Signals.Select(static s => s.VerificationState), Is.All.EqualTo(SignalVerificationState.Candidate));
            Assert.That(pack.LicenseNotice, Does.Contain("CC BY-SA 4.0"));
            Assert.That(output, Does.Contain("Imported: 2").And.Contain("Skipped: 3"));
            Assert.That(output, Does.Contain("vehicle number").And.Contain("module address").And.Contain("not a service 21 or 22 read"));
        });
    }

    [Test]
    public void OnlyTheMatchingSignalIsPromotedAndBoundToTheCalibration()
    {
        Import();

        (int exit, string output, string error) = Verify("obdb.RIGHT");

        Assert.That(exit, Is.Zero, output + error);
        VehicleDefinitionPack promoted = Load(PromotedPath);
        Assert.Multiple(() =>
        {
            Assert.That(promoted.CalibrationRestriction, Is.EqualTo(Wave8RecordingSource.Calibration));
            Assert.That(promoted.Signals.Single(static s => s.SignalId == "obdb.RIGHT").Level, Is.EqualTo(2));
            Assert.That(promoted.Signals.Single(static s => s.SignalId == "obdb.UNHEARD").Level, Is.EqualTo(0));
        });
    }

    [Test]
    public void AMismatchingSignalIsRefusedWithTheCountOfDifferences()
    {
        Import(Signalset.Replace("\"div\":4", "\"div\":2", StringComparison.Ordinal));

        (int exit, string output, _) = Verify("obdb.RIGHT");

        Assert.That(exit, Is.Not.Zero);
        Assert.That(output, Does.Contain("40 of 40 paired readings differed"));
        Assert.That(File.Exists(PromotedPath), Is.False);
    }

    [TestCase("obdb.UNHEARD", Wave8RecordingSource.Calibration, "0 paired readings")]
    [TestCase("obdb.ABSENT", Wave8RecordingSource.Calibration, "no signal")]
    [TestCase("obdb.RIGHT", "OTHER-CAL", "another calibration")]
    public void NothingIsPromotedWithoutEvidence(string signal, string calibration, string reason)
    {
        Import();

        (int exit, string output, _) = Verify(signal, calibration);

        Assert.That(exit, Is.Not.Zero);
        Assert.That(output, Does.Contain(reason));
        Assert.That(File.Exists(PromotedPath), Is.False);
    }

    [Test]
    public void AFileWithoutAUsableSignalWritesNoPack()
    {
        (int exit, _, _) = Import("{\"commands\":[]}");

        Assert.That(exit, Is.Not.Zero);
        Assert.That(File.Exists(PackPath), Is.False);
    }

    [Test]
    public void AnOversizedFileIsRefusedAndNoFolderIsNamed()
    {
        (int exit, string output, string error) = Import("{\"notice\":\"" + new string('a', 300_000) + "\",\"commands\":[]}");

        Assert.That(exit, Is.Not.Zero);
        Assert.That(output + error, Does.Contain("larger than 256 KiB"));
        Assert.That(output + error, Does.Not.Contain(Folder));
    }
}
