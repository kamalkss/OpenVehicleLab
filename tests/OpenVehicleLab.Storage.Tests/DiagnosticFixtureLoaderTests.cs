using NUnit.Framework;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class DiagnosticFixtureLoaderTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ovl-fixture-loader-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    public void OversizedDeepAndOutOfRangeNumericInputsAreRejectedSafely()
    {
        string overSizedPath = Path.Combine(_tempDir, "oversized.json");
        File.WriteAllText(overSizedPath, new string(' ', DiagnosticFixtureLoader.MaxFixtureBytes + 64));
        Assert.That(DiagnosticFixtureLoader.TryLoadCase(overSizedPath, null, [], [], out _, out _, out string? sizeErr), Is.False);
        Assert.That(sizeErr, Does.Contain("maximum bounded read size"));

        string wrapPath = Path.Combine(_tempDir, "wrap.json");
        File.WriteAllText(wrapPath, """
            {
              "cases": [
                {
                  "id": "wrap",
                  "responses": [
                    { "source_ecu": "7E8", "service_id": 256, "raw_hex": "410500" }
                  ]
                }
              ]
            }
            """);
        Assert.That(DiagnosticFixtureLoader.TryLoadCase(wrapPath, "wrap", [], [], out _, out _, out string? wrapErr), Is.False);
        Assert.That(wrapErr, Does.Contain("[0..255]"));

        string deepPath = Path.Combine(_tempDir, "deep.json");
        File.WriteAllText(deepPath, new string('[', 25) + new string(']', 25));
        Assert.That(DiagnosticFixtureLoader.TryLoadCase(deepPath, null, [], [], out _, out _, out string? deepErr), Is.False);
        Assert.That(deepErr, Is.Not.Null.And.Not.Empty);

        string longHexPath = Path.Combine(_tempDir, "longhex.json");
        string longHex = new('A', DiagnosticFixtureLoader.MaxHexLength + 2);
        File.WriteAllText(longHexPath, $$"""
            {
              "cases": [
                {
                  "id": "longhex",
                  "responses": [
                    { "source_ecu": "7E8", "service_id": 1, "raw_hex": "{{longHex}}" }
                  ]
                }
              ]
            }
            """);
        Assert.That(DiagnosticFixtureLoader.TryLoadCase(longHexPath, "longhex", [], [], out _, out _, out string? hexErr), Is.False);
        Assert.That(hexErr, Does.Contain("exceeds maximum"));
    }

    [Test]
    public void AbsentPayloadKindAcceptsEmptyHexWithoutError()
    {
        string path = Path.Combine(_tempDir, "absent.json");
        File.WriteAllText(path, """
            {
              "cases": [
                {
                  "id": "absent",
                  "responses": [
                    { "source_ecu": "7E8", "service_id": 1, "payload_kind": "QueryTimeout", "note": "timed out" }
                  ]
                }
              ]
            }
            """);

        var responses = new List<DiagnosticResponseEnvelope>();
        bool ok = DiagnosticFixtureLoader.TryLoadCase(path, "absent", responses, [], out string? label, out _, out string? error);

        Assert.That(ok, Is.True, error);
        Assert.That(label, Is.EqualTo("absent"));
        Assert.That(responses, Has.Count.EqualTo(1));
        Assert.That(responses[0].PayloadKind, Is.EqualTo(ObdRawPayloadKind.QueryTimeout));
    }

    [TestCase("\"fixture_id\": \"ovl.synthetic.mine\",", EvidenceOrigin.Synthetic)]
    [TestCase("\"fixture_id\": \"my-car\",", EvidenceOrigin.Unknown)]
    [TestCase("", EvidenceOrigin.Unknown)]
    public void OnlyAFileThatNamesItselfSyntheticCountsAsSynthetic(string header, EvidenceOrigin expected)
    {
        string path = Path.Combine(_tempDir, "origin.json");
        File.WriteAllText(path, $$"""{ {{header}} "cases": [ { "id": "a", "responses": [] } ] }""");

        Assert.That(DiagnosticFixtureLoader.TryLoadCase(path, null, [], [], out _, out EvidenceOrigin origin, out _), Is.True);
        Assert.That(origin, Is.EqualTo(expected));
    }
}
