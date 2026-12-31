using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed partial class CarReadTableTests
{
    private static readonly string[] AllowedServices = ["01", "02", "03", "06", "07", "09", "0A"];

    [Test]
    public void TextSourceMatchesCSharpMirror()
    {
        var text = ReadTextTable();
        Assert.That(text.Select(static t => (t.Id, t.Request)).ToArray(),
            Is.EqualTo(CarReadTable.Entries.Select(static e => (e.Id, e.RequestHex)).ToArray()));
        Assert.That(text.Select(static t => t.Label).ToArray(),
            Is.EqualTo(CarReadTable.Entries.Select(static e => e.Label).ToArray()));
    }

    [Test]
    public void ChecksumMatchesTextAndBothMirrors()
    {
        var text = ReadTextTable();
        uint computed = Fnv1a32(string.Concat(text.Select(static t => t.Id + " " + t.Request + "\n")));

        Assert.That(computed, Is.EqualTo(CarReadTable.Checksum), "C# checksum constant is stale.");
        Assert.That(ReadCppChecksum(), Is.EqualTo(CarReadTable.Checksum), "C++ checksum constant differs.");
    }

    [Test]
    public void CppMirrorListsTheSameEntriesInOrder()
    {
        var cpp = ReadCppEntries();
        Assert.That(cpp.Select(static c => (c.Id, c.Request, c.Label)).ToArray(),
            Is.EqualTo(CarReadTable.Entries.Select(static e => (e.Id, e.RequestHex, e.Label)).ToArray()));
    }

    [Test]
    public void EveryRequestUsesOnlyTheAllowedServices()
    {
        foreach (var entry in CarReadTable.Entries)
        {
            Assert.That(entry.RequestHex.Length % 2, Is.Zero, $"{entry.Id}: odd hex length");
            string service = entry.RequestHex[..2];
            Assert.That(AllowedServices, Does.Contain(service), $"{entry.Id}: service {service} is not allowed");
        }
    }

    [Test]
    public void RequestLengthsMatchTheirService()
    {
        foreach (var entry in CarReadTable.Entries)
        {
            string service = entry.RequestHex[..2];
            int length = entry.RequestHex.Length / 2;
            bool ok = service switch
            {
                "01" or "06" => length == 2, // service + PID or monitor ID
                "09" => entry.RequestHex is "0900" or "0904" or "0906" or "0908" or "090A" or "090B", // never 0902, the VIN
                "02" => length == 3,       // mode 02: service + PID + frame
                _ => length == 1,          // 03, 07, 0A: service only
            };
            Assert.That(ok, Is.True, $"{entry.Id}: unexpected length {length} for service {service}");
        }
    }

    [Test]
    public void ProfilesNeverClaimVerification()
    {
        var profiles = ReadProfiles();
        Assert.That(profiles, Is.Not.Empty);
        foreach (var (id, _, _, _, _, _, readTable, status) in profiles)
        {
            Assert.That(status, Is.EqualTo("expected-unconfirmed").Or.EqualTo("blocked"), $"{id}: status '{status}'");
            Assert.That(readTable, Is.EqualTo(CarReadTable.Version).Or.EqualTo("none"), $"{id}: read table '{readTable}'");
        }

        var civic = profiles.Single(static p => p.Id == "honda-civic-2008-uk");
        Assert.That(civic.Status, Is.EqualTo("blocked"));
        Assert.That(civic.ReadTable, Is.EqualTo("none"));
    }

    [Test]
    public void AppCarListMatchesTheProfileFile()
    {
        var expected = ReadProfiles().Select(static p => (p.Id, Command: p.Status == "blocked" ? null : p.IdBits == "29" ? "ATSP7" : "ATSP6"));
        Assert.That(CarProfile.All.Select(static c => (c.Id, Command: c.ProtocolCommand?.WireCommand)), Is.EqualTo(expected));
    }

    /// <summary>The words about the connection in car.json are for people. They must say the same as the reviewed list.</summary>
    [Test]
    public void TheCarFilesDescribeTheSameConnection()
    {
        var expected = ReadProfiles().Select(static p => (p.Id, Text: p.Status == "blocked" ? null : $"{p.Protocol}, {p.Bitrate[..^3]} kbit/s, {p.IdBits}-bit"));
        Assert.That(CarKnowledge.Cars.Select(static c => (c.Car!.Id, Text: c.Car.Fact("connection"))), Is.EqualTo(expected));
    }

    private static List<(string Id, string Request, string Label)> ReadTextTable() =>
        ReadLines("vehicle-profiles/car-read-table.v3.txt")
            .Select(static l => l.Split('|', StringSplitOptions.TrimEntries))
            .Where(static p => p.Length == 3)
            .Select(static p => (p[0], p[1], p[2]))
            .ToList();

    private static List<(string Id, string Market, string Protocol, string Bitrate, string IdBits, string Pins, string ReadTable, string Status)> ReadProfiles() =>
        ReadLines("vehicle-profiles/car-profiles.v1.txt")
            .Select(static l => l.Split('|', StringSplitOptions.TrimEntries))
            .Where(static p => p.Length == 8)
            .Select(static p => (p[0], p[1], p[2], p[3], p[4], p[5], p[6], p[7]))
            .ToList();

    private static List<(string Id, string Request, string Label)> ReadCppEntries()
    {
        var result = new List<(string, string, string)>();
        foreach (Match m in CppEntryPattern().Matches(ReadRepoFile("firmware/protocol/include/ovl/car_read_table.hpp")))
        {
            result.Add((m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value));
        }

        return result;
    }

    private static uint ReadCppChecksum()
    {
        Match m = CppChecksumPattern().Match(ReadRepoFile("firmware/protocol/include/ovl/car_read_table.hpp"));
        Assert.That(m.Success, Is.True, "C++ checksum constant not found.");
        return Convert.ToUInt32(m.Groups[1].Value, 16);
    }

    private static uint Fnv1a32(string text)
    {
        uint hash = 2166136261;
        foreach (byte b in System.Text.Encoding.ASCII.GetBytes(text))
        {
            hash = unchecked((hash ^ b) * 16777619);
        }

        return hash;
    }

    private static string[] ReadLines(string relative) =>
        ReadRepoFile(relative).Split('\n')
            .Select(static l => l.TrimEnd('\r'))
            .Where(static l => l.Length > 0 && !l.StartsWith('#'))
            .ToArray();

    private static string ReadRepoFile(string relative)
    {
        string dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "OpenVehicleLab.slnx")))
        {
            dir = Path.GetDirectoryName(dir)!;
        }

        Assert.That(dir, Is.Not.Null, "Repository root not found.");
        return File.ReadAllText(Path.Combine(dir!, relative));
    }

    [GeneratedRegex("""\{"([^"]+)", "([0-9A-F]+)", "([^"]*)"\}""")]
    private static partial Regex CppEntryPattern();

    [GeneratedRegex("kCarReadTableChecksum = 0x([0-9A-Fa-f]+)u")]
    private static partial Regex CppChecksumPattern();
}
