using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>The rest of the standard: asked only when the car lists it. The car here is a table of replies.</summary>
[TestFixture]
public sealed class ExtendedReadTests
{
    private static readonly string[] Listed = ["0151", "0160", "0161", "0600", "0601", "0900", "090A"];

    [Test]
    [Category("Slow")]
    public async Task FollowsTheSupportedListsAndSavesWhatItCannotDecode()
    {
        string workspace = Directory.CreateTempSubdirectory("ovl-extended-").FullName;
        try
        {
            var car = new TableCar();
            await using var session = new ElmAcquisitionSession(
                ElmConnectionProfile.CreateCarReader(CarProfile.LexusIs250, CarReaderTarget.BenchPretendCar));
            await session.ConnectAsync(car);

            await using (ElmObservationSource source = session.CreateRecordingSource(
                [Op("010C")], TimeSpan.Zero, 1, null))
            {
                RecordingResult result = await RecordingCoordinator.RecordAsync(
                    source, new SqliteSessionStore(workspace), RecordingOptions.Default, "extended", CancellationToken.None);
                Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), string.Join(",", result.CompletenessReasons));
            }

            await using var reader = await new SqliteSessionStore(workspace).OpenTerminalSnapshotAsync("extended");
            DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);

            Assert.Multiple(() =>
            {
                Assert.That(car.Asked, Is.SupersetOf(Listed));
                Assert.That(car.Asked, Has.No.Member("0152").And.No.Member("0162").And.No.Member("0902"));
                Assert.That(car.Asked.Count(c => c == "0151"), Is.EqualTo(1));
                Assert.That(report.MalformedResponses, Is.Empty);
                Assert.That(DiagnosticSensorCatalogBuilder.Build(report).Any(r => r.ServiceId == 0x01 && r.ParameterId == 0x51), Is.True);
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Test]
    public async Task TheRecordLimitAlsoStopsTheOneTimeReadsLeftOver()
    {
        var car = new TableCar();
        ElmConnectionProfile profile = ElmConnectionProfile.CreateCarReader(CarProfile.LexusIs250, CarReaderTarget.BenchPretendCar) with { MaxRecords = 1 };
        await using var session = new ElmAcquisitionSession(profile);
        await session.ConnectAsync(car);

        await using ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 1, null);
        await foreach (var _ in source.ReadAsync(CancellationToken.None))
        {
        }

        Assert.That(car.Asked, Has.No.Member("0904").And.No.Member("06A0").And.No.Member("0600").And.No.Member("0900"));
    }

    [Test]
    public async Task ItSaysHowManyOneTimeReadsAreLeftAndZeroOnlyWhenAllWereAnswered()
    {
        var car = new TableCar();
        await using var session = new ElmAcquisitionSession(
            ElmConnectionProfile.CreateCarReader(CarProfile.LexusIs250, CarReaderTarget.BenchPretendCar));
        await session.ConnectAsync(car);
        await using ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 20, null);
        Assert.That(source.OneTimeReadsLeft, Is.Null);
        var asked = new List<(string Command, int? Left)>();
        car.OnAsked = command => asked.Add((command, source.OneTimeReadsLeft));

        await foreach (var _ in source.ReadAsync(CancellationToken.None))
        {
        }

        Assert.Multiple(() =>
        {
            Assert.That(asked.First(static a => a.Command == "03").Left, Is.Null, "not known before the fault codes were read");
            Assert.That(asked.Where(static a => a.Command is not ("010C" or "03" or "07" or "0A")).Select(static a => a.Left), Has.All.GreaterThan(0));
            Assert.That(asked.First(static a => a.Command == "010C").Left, Is.GreaterThan(0), "the long ones come after the first round");
            Assert.That(asked[^1], Is.EqualTo(("010C", (int?)0)));
        });
    }

    private static ElmApprovedOperation Op(string command) =>
        ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? op) ? op! : throw new ArgumentException(command);

    private sealed class TableCar : IElmTextTransport
    {
        private static readonly Dictionary<string, string> Replies = new()
        {
            ["ATZ"] = $"OVL-CAR-READER 1 TABLE {CarReadTable.Checksum:X8} ACTIVE 1 FLOW 1",
            ["ATDPN"] = "6",
            ["0100"] = "7E8 06 41 00 00 10 00 01",
            ["0120"] = "7E8 06 41 20 00 00 00 01",
            ["0140"] = "7E8 06 41 40 00 00 80 01",
            ["0160"] = "7E8 06 41 60 80 00 00 00",
            ["0151"] = "7E8 03 41 51 01",
            ["0161"] = "7E8 03 41 61 7D",
            ["010C"] = "7E8 04 41 0C 0C 80",
            ["03"] = "7E8 02 43 00",
            ["07"] = "7E8 02 47 00",
            ["0A"] = "7E8 02 4A 00",
            ["0600"] = "7E8 06 46 00 80 00 00 00",
            ["0601"] = "7E8 10 0A 46 01 01 0A 00 01\r7E8 21 00 00 00 02 00 00 00",
            ["0900"] = "7E8 06 49 00 00 40 00 00",
            ["090A"] = "7E8 05 49 0A 01 45 43",
        };

        private string _pending = string.Empty;

        public List<string> Asked { get; } = [];

        public Action<string>? OnAsked { get; set; }

        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
        {
            string command = commandWithTerminator.TrimEnd('\r');
            Asked.Add(command);
            OnAsked?.Invoke(command);
            string reply = Replies.TryGetValue(command, out string? known) ? known
                : command.StartsWith("AT", StringComparison.Ordinal) ? "OK" : "NO DATA";
            _pending = reply + "\r\r>";
            return ValueTask.CompletedTask;
        }

        public ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>(_pending);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
