using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Case archives built and checked in memory. All content is invented.</summary>
[TestFixture]
public sealed class CaseArchiveTests
{
    private static readonly DateTimeOffset Created = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] SortedNames = ["manifest.json", "readings.csv", "report.html", "summary.txt"];

    private static CaseEntry Entry(string path, string text) => new(path, Encoding.UTF8.GetBytes(text));

    private static CaseEntry[] Entries() =>
    [
        Entry("summary.txt", "Two readings.\nEngine speed 800 rpm, fuel 1.2 L/h.\n"),
        Entry("report.html", "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/></head><body><h1>Report</h1><h2>A/F ratio</h2><br/></body></html>"),
        new("readings.csv", (byte[])[0xEF, 0xBB, 0xBF, .. "time,value\n0,800\n"u8]),
    ];

    private static byte[] Write(params CaseEntry[] entries)
    {
        using var output = new MemoryStream();
        CaseArchiveWriter.Write(output, new CaseArchive("session-1", "1.0.0", Created, [.. entries]));
        return output.ToArray();
    }

    private static CaseVerification Verify(byte[] archive) => CaseArchiveVerifier.Verify(new MemoryStream(archive));

    /// <summary>The same archive with entries changed, added or removed behind the manifest's back.</summary>
    private static byte[] Edit(byte[] archive, Action<ZipArchive> change)
    {
        var stream = new MemoryStream();
        stream.Write(archive);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            change(zip);
        }

        return stream.ToArray();
    }

    private static void Put(ZipArchive zip, string name, string text)
    {
        using Stream entry = zip.CreateEntry(name).Open();
        entry.Write(Encoding.UTF8.GetBytes(text));
    }

    [Test]
    public void AnArchiveVerifiesAndItsManifestListsEveryFileInOrder()
    {
        byte[] archive = Write(Entries());

        CaseVerification result = Verify(archive);

        Assert.That(result.IsValid, Is.True, result.Problem);
        using var zip = new ZipArchive(new MemoryStream(archive));
        Assert.That(zip.Entries.Select(static e => e.FullName), Is.EqualTo(SortedNames).AsCollection);
        using JsonDocument manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        JsonElement root = manifest.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(root.GetProperty("formatVersion").GetString(), Is.EqualTo("ovl.case-archive.v1"));
            Assert.That(root.GetProperty("shareSafe").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("sessionId").GetString(), Is.EqualTo("session-1"));
            Assert.That(root.GetProperty("createdUtc").GetString(), Is.EqualTo("2026-12-26T10:00:00Z"));
            Assert.That(root.GetProperty("files").EnumerateArray().Select(static f => f.GetProperty("path").GetString()),
                Is.EqualTo(SortedNames.Skip(1)).AsCollection);
            Assert.That(root.GetProperty("files")[0].GetProperty("sha256").GetString(), Does.Match("^[0-9a-f]{64}$"));
        });
    }

    [Test]
    public void TheSameInputGivesTheSameBytes() => Assert.That(Write(Entries()), Is.EqualTo(Write([.. Entries().Reverse()])).AsCollection);

    [Test]
    public void AChangedAddedOrRemovedFileIsNamed()
    {
        byte[] archive = Write(Entries());

        CaseVerification changed = Verify(Edit(archive, static zip =>
        {
            zip.GetEntry("summary.txt")!.Delete();
            Put(zip, "summary.txt", "Two readings.\nEngine speed 900 rpm, fuel 1.2 L/h.\n");
        }));
        CaseVerification added = Verify(Edit(archive, static zip => Put(zip, "extra.txt", "more")));
        CaseVerification removed = Verify(Edit(archive, static zip => zip.GetEntry("readings.csv")!.Delete()));

        Assert.Multiple(() =>
        {
            Assert.That((changed.IsValid, string.Join(' ', changed.TamperedFiles)), Is.EqualTo((false, "summary.txt")));
            Assert.That((added.IsValid, string.Join(' ', added.UnexpectedFiles)), Is.EqualTo((false, "extra.txt")));
            Assert.That((removed.IsValid, string.Join(' ', removed.MissingFiles)), Is.EqualTo((false, "readings.csv")));
        });
    }

    [TestCase("../evil.txt")]
    [TestCase("a/../../evil.txt")]
    [TestCase("/evil.txt")]
    [TestCase("\\evil.txt")]
    [TestCase("C:/evil.txt")]
    public void AnEntryThatCouldEscapeIsRefused(string name)
    {
        CaseVerification result = Verify(Edit(Write(Entries()), zip => Put(zip, name, "x")));

        Assert.That((result.IsValid, result.Problem), Is.EqualTo((false, (string?)"An entry has a path that is not allowed.")));
    }

    [Test]
    public void ADuplicateNameIsRefused()
    {
        CaseVerification result = Verify(Edit(Write(Entries()), static zip => Put(zip, "Summary.txt", "x")));

        Assert.That((result.IsValid, result.Problem), Is.EqualTo((false, (string?)"Two entries have the same name.")));
    }

    [Test]
    public void TooManyOrTooLargeEntriesAreRefused()
    {
        CaseVerification many = Verify(Edit(Write(Entries()), static zip =>
        {
            for (int i = 0; i < 101; i++)
            {
                Put(zip, $"f{i}.txt", "x");
            }
        }));
        CaseVerification bomb = Verify(Edit(Write(Entries()), static zip =>
        {
            using Stream entry = zip.CreateEntry("zeros.bin", CompressionLevel.SmallestSize).Open();
            byte[] block = new byte[1024 * 1024];
            for (int i = 0; i <= 64; i++)
            {
                entry.Write(block);
            }
        }));

        Assert.Multiple(() =>
        {
            Assert.That(many.Problem, Does.Contain("100"));
            Assert.That(bomb.IsValid, Is.False);
            Assert.That(bomb.Problem, Does.Contain("64 MiB"));
        });
    }

    [Test]
    public void SomethingThatIsNotAnArchiveOrHasNoManifestIsRefused()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Verify("not a zip"u8.ToArray()).IsValid, Is.False);
            Assert.That(Verify(Edit(Write(Entries()), static zip => zip.GetEntry("manifest.json")!.Delete())).Problem, Does.Contain("manifest"));
            Assert.That(Verify(Edit(Write(Entries()), static zip =>
            {
                zip.GetEntry("manifest.json")!.Delete();
                Put(zip, "manifest.json", "{\"formatVersion\":\"ovl.case-archive.v2\",\"shareSafe\":true,\"files\":[]}");
            })).IsValid, Is.False);
            Assert.That(CaseArchiveVerifier.Verify(Path.Combine(Path.GetTempPath(), "ovl-no-such-archive.zip")).IsValid, Is.False);
        });
    }

    [TestCase("summary.txt", "VIN 1HGCM82633A004352", TestName = "vehicle number")]
    [TestCase("report.html", "<p>1HGCM82633A004352</p>", TestName = "vehicle number in markup")]
    [TestCase("summary.txt", "saved in C:\\Users\\someone\\x.txt", TestName = "Windows path")]
    [TestCase("summary.txt", "from /home/someone/x", TestName = "Unix path")]
    [TestCase("summary.txt", "adapter AA:BB:CC:DD:EE:FF", TestName = "device address")]
    [TestCase("notes.txt", "fine", TestName = "unapproved name")]
    [TestCase("manifest.json", "{}", TestName = "manifest from the caller")]
    [TestCase("sub/summary.txt", "fine", TestName = "folder")]
    public void PrivateContentOrAnUnapprovedNameIsNeverArchived(string path, string text)
    {
        using var output = new MemoryStream();

        Assert.That(() => CaseArchiveWriter.Write(output, new CaseArchive("s", "1", Created, [Entry(path, text)])),
            Throws.InvalidOperationException);
        Assert.That(output.Length, Is.Zero);
    }

    [Test]
    public void BytesThatAreNotTextAndAPrivateSessionIdAreRefused()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => Write(new CaseEntry("summary.txt", (byte[])[0xFF, 0xFE, 0x00])), Throws.InvalidOperationException);
            Assert.That(() => CaseArchiveWriter.Write(new MemoryStream(),
                new CaseArchive("1HGCM82633A004352", "1", Created, [Entry("summary.txt", "x")])), Throws.InvalidOperationException);
            Assert.That(() => Write(Entry("summary.txt", "a"), Entry("summary.txt", "b")), Throws.InvalidOperationException);
        });
    }
}
