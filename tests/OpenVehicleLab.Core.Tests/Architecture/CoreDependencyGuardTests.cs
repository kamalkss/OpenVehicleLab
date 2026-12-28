using NUnit.Framework;

namespace OpenVehicleLab.Core.Tests.Architecture;

[TestFixture]
public sealed class CoreDependencyGuardTests
{
    [Test]
    public async Task CoreEvaluatedProjectHasNoProhibitedReferences()
    {
        string repoRoot = TestPaths.FindRepositoryRoot();
        string coreCsprojPath = Path.Combine(
            repoRoot,
            "src",
            "OpenVehicleLab.Core",
            "OpenVehicleLab.Core.csproj"
        );
        IReadOnlyList<string> violations = await CoreDependencyGuard.ValidateEvaluatedProjectAsync(
            coreCsprojPath,
            TestPaths.GetBuildConfiguration()
        );
        Assert.That(violations, Is.Empty, string.Join(Environment.NewLine, violations));
    }

    [Test]
    public void CoreLockFileHasNoExternalDependencies()
    {
        string repoRoot = TestPaths.FindRepositoryRoot();
        string lockFilePath = Path.Combine(
            repoRoot,
            "src",
            "OpenVehicleLab.Core",
            "packages.lock.json"
        );
        Assert.That(
            File.Exists(lockFilePath),
            Is.True,
            $"Expected Core lockfile at '{lockFilePath}'."
        );
        string json = File.ReadAllText(lockFilePath);
        IReadOnlyList<string> violations = CoreDependencyGuard.ValidateLockFileJson(json);
        Assert.That(violations, Is.Empty, string.Join(Environment.NewLine, violations));
    }

    [Test]
    public void ValidateLockFileJsonRejectsExternalDependencyAndMalformedLockFile()
    {
        const string nonEmptyLockFile = """
            {
              "version": 2,
              "dependencies": {
                "net10.0": {
                  "Microsoft.Data.Sqlite": { "type": "Direct", "resolved": "10.0.0" }
                }
              }
            }
            """;
        IReadOnlyList<string> violations = CoreDependencyGuard.ValidateLockFileJson(
            nonEmptyLockFile
        );
        Assert.That(violations, Has.Count.EqualTo(1));
        Assert.That(violations[0], Does.Contain("Microsoft.Data.Sqlite"));
        IReadOnlyList<string> malformed = CoreDependencyGuard.ValidateLockFileJson("{}");
        Assert.That(malformed, Has.Count.EqualTo(1));
        Assert.That(malformed[0], Does.Contain("dependencies"));
    }

    [Test]
    public void CoreCompiledAssemblyReferencesOnlyAllowedPortableRuntimeAssemblies()
    {
        IReadOnlyList<string> violations = CoreDependencyGuard.ValidateAssembly(
            typeof(ProductInfo).Assembly
        );
        Assert.That(violations, Is.Empty, string.Join(Environment.NewLine, violations));
    }

    [Test]
    public void ValidateCompiledReferencesPermitsApprovedPortableFacilitiesAndRejectsForbiddenOnes()
    {
        string[] allowed =
        [
            "System.Runtime",
            "System.Collections.Immutable",
            "System.Security.Cryptography",
            "System.Threading.Channels",
            "System.Text.Json",
        ];
        Assert.That(CoreDependencyGuard.ValidateCompiledReferences(allowed), Is.Empty);
        string[] forbidden =
        [
            "System.Runtime",
            "System.IO.Ports",
            "OpenVehicleLab.Cli",
            "Microsoft.Data.Sqlite",
        ];
        IReadOnlyList<string> violations = CoreDependencyGuard.ValidateCompiledReferences(
            forbidden
        );
        Assert.That(violations, Has.Count.EqualTo(3));
        Assert.That(violations, Has.Some.Contains("System.IO.Ports"));
        Assert.That(violations, Has.Some.Contains("OpenVehicleLab.Cli"));
        Assert.That(violations, Has.Some.Contains("Microsoft.Data.Sqlite"));
    }

    [Test]
    public async Task ValidateEvaluatedProjectDetectsInheritedPackageReferenceFromDirectoryBuildProps()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ovl-arch-neg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "Directory.Build.props"),
                """
                <Project>
                  <ItemGroup>
                    <PackageReference Include="Microsoft.Data.Sqlite" Version="10.0.0" />
                  </ItemGroup>
                </Project>
                """
            );
            string projPath = Path.Combine(tempDir, "FakeCore.csproj");
            await File.WriteAllTextAsync(
                projPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """
            );
            IReadOnlyList<string> violations =
                await CoreDependencyGuard.ValidateEvaluatedProjectAsync(projPath);
            Assert.That(
                violations,
                Has.Some.Contains("PackageReference").And.Some.Contains("Microsoft.Data.Sqlite")
            );
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task ValidateEvaluatedProjectDetectsProjectFrameworkAndExplicitAssemblyReferences()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"ovl-arch-neg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            // Isolate from repo root Directory.Build.props / Directory.Packages.props
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "Directory.Build.props"),
                "<Project />"
            );
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "Directory.Packages.props"),
                "<Project />"
            );
            string projPath = Path.Combine(tempDir, "FakeCore.csproj");
            await File.WriteAllTextAsync(
                projPath,
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\OpenVehicleLab.Storage.Sqlite\OpenVehicleLab.Storage.Sqlite.csproj" />
                    <FrameworkReference Include="Microsoft.WindowsDesktop.App.WPF" />
                    <Reference Include="SomeVendorAdapter.dll" />
                  </ItemGroup>
                </Project>
                """
            );
            IReadOnlyList<string> violations =
                await CoreDependencyGuard.ValidateEvaluatedProjectAsync(projPath);
            Assert.That(
                violations,
                Has.Some.Contains("ProjectReference")
                    .And.Some.Contains("OpenVehicleLab.Storage.Sqlite")
            );
            Assert.That(
                violations,
                Has.Some.Contains("FrameworkReference")
                    .And.Some.Contains("Microsoft.WindowsDesktop.App.WPF")
            );
            Assert.That(
                violations,
                Has.Some.Contains("Reference").And.Some.Contains("SomeVendorAdapter.dll")
            );
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
