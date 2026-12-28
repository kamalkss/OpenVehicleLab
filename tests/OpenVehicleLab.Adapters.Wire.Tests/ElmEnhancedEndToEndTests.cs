using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.HealthCheck;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// Two invented cars with several modules, read through the gate G4 engine and decoded from the saved records alone.
/// Every address layout, identifier and scaling here is made up for the test and says nothing about a real car.
/// </summary>
[TestFixture]
public sealed class ElmEnhancedEndToEndTests
{
    private static readonly string[] Is250Modules = ["758:2A", "7B8", "7E8", "7E9"];
    private static readonly string[] ExtraByteCommands = ["ATCEA 2A"];
    private static readonly EnhancedTarget Engine = new("7E0", "7E8");
    private static readonly EnhancedTarget Gearbox = new("7E1", "7E9");
    private static readonly EnhancedTarget Abs = new("7B0", "7B8");
    private static readonly EnhancedTarget Tpms = new("750", "758", 0x2A);
    private static readonly EnhancedTarget HondaEngine = new("18DA10F1", "18DAF110");
    private static readonly EnhancedTarget HondaAbs = new("18DA28F1", "18DAF128");

    private static VehicleDefinitionValidationResult Pack(string make, string model, params (string Id, string Service, string Did, EnhancedTarget? At, int Length)[] signals)
    {
        string rows = string.Join(",", signals.Select(static s => $$"""
            {"signalId":"{{s.Id}}","displayName":"{{s.Id}}","vehicleSystem":"Test","serviceId":"{{s.Service}}",
             "dataIdentifier":"{{s.Did}}","expectedMinPayloadBytes":{{s.Length}},"dataLength":{{s.Length}},"byteOffset":0,
             "byteLength":{{Math.Min(s.Length, 2)}},"isSigned":false,"byteOrder":"BigEndian","scale":1,"offset":0,"unit":"count",
             "sourceReference":"test","level":3
             {{(s.At is { } at ? $",\"txCanId\":\"{at.TxCanId}\",\"rxCanId\":\"{at.RxCanId}\"" : "")}}
             {{(s.At?.ExtendedAddress is { } e ? $",\"extendedAddress\":\"{e:X2}\"" : "")}}}
            """));
        string json = $$"""
            {"formatVersion":"ovl.vehicle-def.v1","definitionId":"pretend","definitionVersion":"1",
             "manufacturer":"{{make}}","model":"{{model}}","licenseNotice":"test","signals":[{{rows}}]}
            """;
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromJson(json, Car(make, model));
        Assert.That(result.IsValid, Is.True, string.Join("; ", result.Errors));
        return result;
    }

    private static VehicleApplicabilityProfile Car(string make, string model) => new("pretend-car", "1.0", manufacturer: make, model: model);

    [Test]
    public async Task APretendIs250IsReadAndDecodedAndC1201PointsBackToTheEngine()
    {
        VehicleDefinitionValidationResult pack = Pack("Lexus", "IS250",
            ("engine.coolant", "21", "01", Engine, 2), ("gearbox.fluid_temp", "21", "01", Gearbox, 2),
            ("tpms.front_left", "21", "30", Tpms, 8), ("abs.wheel_speed", "22", "1001", null, 2), ("dtc.inf_code", "19", "10", null, 2));
        var adapter = new PretendEnhancedAdapter()
            .Answer("7E0 2101", "6101005A")
            .Answer("7E0 1902FF", "5902FF03010009")
            .Answer("7E1 2101", "61010048")
            .Answer("7E1 1902FF", "5902FF")
            .Answer("7B0 1902FF", "5902FF52010109")
            .Answer("7B0 1904520101FF", "59045201010901011001012C")
            .Answer("7B0 1906520101FF", "59065201010910" + "0123")
            .Answer("750:2A 2130", "61302400250026002700");

        List<EnhancedReadOutcome> read = [];
        await using (ElmEnhancedReadExecutor executor = await ElmEnhancedReadExecutor.StartAsync(adapter, pack, TimeSpan.FromMinutes(1)))
        {
            read.Add(await executor.ReadSignalAsync(Engine, [0x21, 0x01], CancellationToken.None));
            read.AddRange(await executor.ReadModuleDtcsAsync(Engine, false, CancellationToken.None));
            read.Add(await executor.ReadSignalAsync(Gearbox, [0x21, 0x01], CancellationToken.None));
            read.AddRange(await executor.ReadModuleDtcsAsync(Gearbox, true, CancellationToken.None));
            read.AddRange(await executor.ReadModuleDtcsAsync(Abs, true, CancellationToken.None));
            read.Add(await executor.ReadSignalAsync(Tpms, [0x21, 0x30], CancellationToken.None));
        }

        DiagnosticInvestigationReport report = Investigate(Car("Lexus", "IS250"), pack, read);
        SystemHealthMatrix matrix = SystemHealthMatrixBuilder.Build(report);

        Assert.That(read.Select(static o => o.Status), Has.All.EqualTo(EnhancedReadStatus.Answered));
        Assert.That(report.MalformedResponses, Is.Empty);
        Assert.That(Values(report), Is.EquivalentTo(new[]
        {
            ("7E8", "engine.coolant", 90L), ("7E9", "gearbox.fluid_temp", 72L), ("758:2A", "tpms.front_left", 0x2400L),
        }));
        UdsDtcRecord snapshot = report.DtcRecords.Single(static r => r.SubFunction == 0x04);
        Assert.That((snapshot.SourceEcu, snapshot.DisplayCode, snapshot.Values.Single().Decoded.Single().Value!.Value.Mantissa),
            Is.EqualTo(("7B8", "C1201-01", 300L)));
        Assert.That(report.DtcRecords.Single(static r => r.SubFunction == 0x06).InfCode, Is.EqualTo("291"));
        Assert.That(matrix.Rows.Select(static r => r.ModuleId), Is.EquivalentTo(Is250Modules));
        CrossEcuFaultLink link = matrix.Links.Single();
        Assert.That((link.ModuleId, link.Code, link.RelatedModuleId), Is.EqualTo(("7B8", "C1201", "7E8")));
        Assert.That(adapter.Commands.Where(static c => c.StartsWith("ATCEA", StringComparison.Ordinal)), Is.EqualTo(ExtraByteCommands));
    }

    [Test]
    public async Task APretend29BitHondaIsReadAndDecoded()
    {
        VehicleDefinitionValidationResult pack = Pack("Honda", "CR-V",
            ("engine.load", "22", "2610", HondaEngine, 2), ("abs.pressure", "22", "2620", HondaAbs, 2));
        var adapter = new PretendEnhancedAdapter()
            .Answer("DA10F1 222610", "62261001F4")
            .Answer("DA10F1 1902FF", "5902FF03010009")
            .Answer("DA28F1 222620", "6226200032")
            .Answer("DA28F1 1902FF", "5902FFC1000009");

        List<EnhancedReadOutcome> read = [];
        await using (ElmEnhancedReadExecutor executor = await ElmEnhancedReadExecutor.StartAsync(adapter, pack, TimeSpan.FromMinutes(1)))
        {
            read.Add(await executor.ReadSignalAsync(HondaEngine, [0x22, 0x26, 0x10], CancellationToken.None));
            read.AddRange(await executor.ReadModuleDtcsAsync(HondaEngine, false, CancellationToken.None));
            read.Add(await executor.ReadSignalAsync(HondaAbs, [0x22, 0x26, 0x20], CancellationToken.None));
            read.AddRange(await executor.ReadModuleDtcsAsync(HondaAbs, false, CancellationToken.None));
        }

        DiagnosticInvestigationReport report = Investigate(Car("Honda", "CR-V"), pack, read);
        SystemHealthMatrix matrix = SystemHealthMatrixBuilder.Build(report);

        Assert.That(report.MalformedResponses, Is.Empty);
        Assert.That(Values(report), Is.EquivalentTo(new[] { ("18DAF110", "engine.load", 500L), ("18DAF128", "abs.pressure", 50L) }));
        Assert.That(matrix.Rows.Select(static r => (r.ModuleId, r.Status)), Is.EqualTo(new[]
        {
            ("18DAF110", SystemHealthStatus.FaultsPresent), ("18DAF128", SystemHealthStatus.FaultsPresent),
        }));
        Assert.That(matrix.Rows[1].Codes.Single(), Does.StartWith("U0100"));
    }

    private static IEnumerable<(string?, string, long)> Values(DiagnosticInvestigationReport report) => report.DecodedMeasurements
        .Where(static m => m.Validity == SampleValidity.Valid)
        .Select(static m => (m.SourceEcu, m.SignalId, m.Value!.Value.Mantissa));

    /// <summary>Saved as ovl.uds.raw.v1, read back, and handed on as session replay does.</summary>
    private static DiagnosticInvestigationReport Investigate(
        VehicleApplicabilityProfile car, VehicleDefinitionValidationResult pack, IEnumerable<EnhancedReadOutcome> read)
    {
        ImmutableArray<DiagnosticResponseEnvelope> replies =
        [
            .. read.Select(static outcome =>
            {
                Assert.That(EnhancedDiagnosticRawEnvelopeV1.TryDecode(outcome.Record.Encode(), out EnhancedDiagnosticRawEnvelopeV1? saved, out string? error), Is.True, error);
                return new DiagnosticResponseEnvelope(
                    saved!.SourceEcu, saved.RequestedService!.Value, Convert.ToHexString(saved.ApplicationPayload.AsSpan()),
                    Note: saved.TransportContext, PayloadKind: saved.PayloadKind, EcuVerification: saved.EcuVerification,
                    ExpectedIdentifier16: saved.RequestedIdentifier16, ExpectedSubFunction: saved.RequestedSubFunction);
            }),
        ];
        return OfflineDiagnosticInvestigator.Investigate(car, null, replies, vehicleDefinition: pack.Pack);
    }
}
