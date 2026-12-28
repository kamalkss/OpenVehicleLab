using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>F-SEC1: delimiter detection must not materialise an attacker-sized first line.</summary>
[TestFixture]
public sealed class CsvPreviewDelimiterBoundTests
{
    private string _dir = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ovl-csvprev-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string WriteFile(string name, string content)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Test]
    public void SingleHugeLineWithoutNewlineIsRejectedWithBoundedAllocation()
    {
        // 24 MiB of 'a' on one line, no delimiter and no newline (under the 32 MiB file cap).
        string path = Path.Combine(_dir, "huge-line.csv");
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
        {
            byte[] chunk = new byte[1024 * 1024];
            Array.Fill(chunk, (byte)'a');
            for (int i = 0; i < 24; i++)
            {
                fs.Write(chunk, 0, chunk.Length);
            }
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => CsvPreviewResult.InspectFile(path));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        TestContext.Progress.WriteLine($"F-SEC1 allocated bytes: {allocated}");
        // Unbounded ReadLine() allocates >= 48 MiB (UTF-16) here; the bounded path must stay far below 4 MiB.
        Assert.That(allocated, Is.LessThan(4L * 1024 * 1024), $"allocated {allocated} bytes");
    }

    [Test]
    public void LegitimateDelimitersAreStillDetected()
    {
        CsvPreviewResult semi = CsvPreviewResult.InspectFile(WriteFile("s.csv", "time;rpm;speed\n0;800;0\n"));
        CsvPreviewResult tab = CsvPreviewResult.InspectFile(WriteFile("t.csv", "time\trpm\tspeed\n0\t800\t0\n"));
        CsvPreviewResult comma = CsvPreviewResult.InspectFile(WriteFile("c.csv", "time,rpm,speed\n0,800,0\n"));
        CsvPreviewResult bom = CsvPreviewResult.InspectFile(WriteFile("b.csv", "﻿time;rpm\r\n0;800\r\n"));

        Assert.That(semi.Delimiter, Is.EqualTo(';'));
        Assert.That(tab.Delimiter, Is.EqualTo('\t'));
        Assert.That(comma.Delimiter, Is.EqualTo(','));
        Assert.That(bom.Delimiter, Is.EqualTo(';'));
        Assert.That(semi.Headers.Length, Is.EqualTo(3));
    }

    [Test]
    public void MaximumLegitimateHeaderLineStillDetectsDelimiter()
    {
        // 128 columns x 1024 chars is the documented per-row ceiling; delimiter must still be found.
        string field = new('x', CsvImportLimits.MaxFieldChars);
        string header = string.Join(';', Enumerable.Repeat(field, CsvImportLimits.MaxColumns - 1));
        CsvPreviewResult r = CsvPreviewResult.InspectFile(WriteFile("max.csv", header + "\n" + header + "\n"));
        Assert.That(r.Delimiter, Is.EqualTo(';'));
        Assert.That(r.Headers.Length, Is.EqualTo(CsvImportLimits.MaxColumns - 1));
    }
}
