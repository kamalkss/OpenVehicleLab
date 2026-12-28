using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenVehicleLab.Core.Tests.Architecture;

/// <summary>
/// ADR 0005: only a click on Allow, in the car build of the desktop app, can write a permission. The command-line tool,
/// the MCP server and the ordinary app have no code that could.
/// </summary>
[TestFixture]
public sealed class PermissionWriterGuardTests
{
    private const string CarFolder = "OpenVehicleLab.Desktop/Car/";
    private static readonly string[] MayUseWriter = [CarFolder + "PermissionPanel.cs", CarFolder + "PermissionWriter.cs"];
    private static readonly string[] MayNameTheFormat = [CarFolder + "PermissionWriter.cs", "OpenVehicleLab.Core/Authorization/OpenPolicy.cs"];

    [Test]
    public void OnlyThePermissionPanelKnowsTheWriter() =>
        Assert.That(FilesWith(@"\bPermissionWriter\b"), Is.EquivalentTo(MayUseWriter));

    [Test]
    public void OnlyOnePlaceGivesPermissionAndItIsTheAllowButton()
    {
        Assert.That(FilesWith(@"\bwriter\.Allow\s*\(|\bWriter\.Allow\s*\("), Is.Empty);
        string panel = Source()[CarFolder + "PermissionPanel.cs"];
        Assert.That(Regex.Count(panel, @"_writer\.Allow\("), Is.EqualTo(1));
        Assert.That(Regex.Count(panel, @"\bAllowClicked\b"), Is.EqualTo(2), "its declaration and the button's click");
        Assert.That(panel, Does.Contain("AllowButton.Click += (_, _) => AllowClicked();"));
        Assert.That(FilesWith(@"AllowButton"), Is.EquivalentTo(new[] { CarFolder + "PermissionPanel.cs" }));
    }

    /// <summary>The strict reader accepts only a file with the format's name in it, so a second writer would have to name it.</summary>
    [Test]
    public void NothingElseCouldWriteTheFile() =>
        Assert.That(FilesWith(@"OpenPolicy\.SchemaId|ovl\.open-authorization"), Is.EquivalentTo(MayNameTheFormat));

    [Test]
    public void TheOrdinaryAppLeavesTheCarFolderOutAndTheOtherProgramsDoNotTakeIt()
    {
        string source = Path.Combine(TestPaths.FindRepositoryRoot(), "src");
        string desktop = File.ReadAllText(Path.Combine(source, "OpenVehicleLab.Desktop", "OpenVehicleLab.Desktop.csproj"));
        Assert.That(
            Regex.IsMatch(desktop, @"<ItemGroup Condition=""'\$\(OvlCar\)' != 'true'"">\s*<Compile Remove=""Car\\\*\*"" />"),
            "the ordinary build must not compile the Car folder");
        foreach (string project in Directory.EnumerateFiles(source, "*.csproj", SearchOption.AllDirectories)
            .Where(static p => !p.EndsWith("OpenVehicleLab.Desktop.csproj", StringComparison.Ordinal)))
        {
            Assert.That(File.ReadAllText(project), Does.Not.Contain("OpenVehicleLab.Desktop"), Path.GetFileName(project));
        }
    }

    private static string[] FilesWith(string pattern) =>
        [.. Source().Where(f => Regex.IsMatch(f.Value, pattern)).Select(static f => f.Key)];

    private static Dictionary<string, string> Source()
    {
        string source = Path.Combine(TestPaths.FindRepositoryRoot(), "src");
        return Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(p => (Name: Path.GetRelativePath(source, p).Replace('\\', '/'), Path: p))
            .Where(static f => !f.Name.Contains("/obj/", StringComparison.Ordinal) && !f.Name.Contains("/bin/", StringComparison.Ordinal))
            .ToDictionary(static f => f.Name, static f => File.ReadAllText(f.Path));
    }
}
