using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Builds an invented recording, reply by reply. Times are in seconds.</summary>
internal sealed class SyntheticRecording(long rate = SyntheticRecording.Hz, string? clockKind = "device-monotonic", int? turbineLevel = null)
{
    public const long Hz = 1_000_000;

    private readonly List<DiagnosticResponseEnvelope> _replies = [];
    private readonly HashSet<int> _segments = [1];
    private readonly List<long> _losses = [];
    private int _segment = 1;
    private long _index;

    public SyntheticRecording Live(double second, byte pid, params byte[] data) => Live(second, pid, "7E8", data);

    public SyntheticRecording Live(double second, byte pid, string? ecu, params byte[] data) =>
        Raw(second, ecu, 0x01, pid, Convert.ToHexString([0x41, pid, .. data]));

    public SyntheticRecording Raw(double second, string? ecu, byte service, byte? pid, string hex)
    {
        _index++;
        var evidence = new DiagnosticEvidenceReference("s", _index, _segment, (long)Math.Round(second * rate), _index, ecu, hex, false);
        _replies.Add(new DiagnosticResponseEnvelope(ecu, service, hex, pid, EvidenceReference: evidence, ExpectedIdentifier16: service == 0x21 ? (ushort)1
            : service == 0x22 ? Convert.ToUInt16(hex[2..6], 16) : null));
        return this;
    }

    /// <summary>One value of the invented hybrid pack definition, read with service 22.</summary>
    public SyntheticRecording Hv(double second, ushort identifier, int raw)
    {
        _hv = true;
        return Raw(second, "7E8", 0x22, null, $"62{identifier:X4}{(ushort)raw:X4}");
    }

    private bool _hv;

    public const ushort BlockMin = 0x1001, BlockMax = 0x1002, PackVolts = 0x1003, PackAmps = 0x1004;

    private static string HvPack(int level)
    {
        static string Signal(string id, ushort did, string unit, string scale, bool signed, int level) => $$"""
            {"signalId":"{{id}}","displayName":"{{id}}","vehicleSystem":"Test","serviceId":34,"dataIdentifier":{{did}},
             "expectedMinPayloadBytes":2,"byteOffset":0,"byteLength":2,"isSigned":{{(signed ? "true" : "false")}},
             "byteOrder":"BigEndian","scale":{{scale}},"offset":0,"unit":"{{unit}}","sourceReference":"invented","level":{{level}}}
            """;
        return $$"""
            {"formatVersion":"ovl.vehicle-def.v1","definitionId":"synthetic.hv","definitionVersion":"1","manufacturer":"Synthetic",
             "model":"Car","verificationStatus":"Candidate","licenseNotice":"invented","signals":[
             {{Signal("hv.block_voltage_min", BlockMin, "V", "0.01", false, level)}},
             {{Signal("hv.block_voltage_max", BlockMax, "V", "0.01", false, level)}},
             {{Signal("hv.pack_voltage", PackVolts, "V", "0.1", false, level)}},
             {{Signal("hv.pack_current", PackAmps, "A", "0.1", true, level)}}]}
            """;
    }

    public int HvLevel { get; init; } = 2;

    /// <summary>The chosen car, when not the invented one.</summary>
    public VehicleApplicabilityProfile? Car { get; init; }

    public SyntheticRecording Segment(int id)
    {
        _segments.Add(_segment = id);
        return this;
    }

    /// <summary>Renumbers later readings so that one place in the recording is a reported loss.</summary>
    public SyntheticRecording Loss(int afterReading)
    {
        for (int i = afterReading; i < _replies.Count; i++)
        {
            DiagnosticEvidenceReference old = _replies[i].EvidenceReference!;
            _replies[i] = _replies[i] with { EvidenceReference = old with { AppendIndex = old.AppendIndex + 1 } };
        }

        _losses.Add(afterReading + 1);
        return this;
    }

    public DiagnosticInvestigationReport Report(
        EvidenceOrigin origin = EvidenceOrigin.Unknown,
        RuleThresholdPack? limits = null,
        IEnumerable<ObdMonitorTestResult>? earlier = null,
        IEnumerable<WheelSpeedSample>? wheels = null) => OfflineDiagnosticInvestigator.Investigate(
        Car ?? new VehicleApplicabilityProfile("synthetic", "1", "Synthetic", "Car"),
        manualDtcs: null,
        _replies,
        clockSegments: clockKind is null ? default : [.. _segments.Select(s => new ClockSegment(s, "synthetic", clockKind, rate))],
        lossGapAppendIndices: [.. _losses],
        vehicleDefinition: _hv ? VehicleDefinitionLoader.LoadFromJson(HvPack(HvLevel)).Pack
            : turbineLevel is null ? null : VehicleDefinitionLoader.LoadFromJson(TurbinePack(turbineLevel.Value)).Pack,
        sessionId: "s",
        sessionOrigin: origin,
        ruleThresholds: limits,
        priorMonitorResults: [.. earlier ?? []],
        wheelSpeeds: [.. wheels ?? []]);

    public DerivedSignalEvaluationResult Evaluate(params AdapterVoltageReading[] adapter) =>
        DerivedSignalEvaluator.Evaluate(Report(), [.. adapter]);

    public DerivedSignalSample[] Of(string signalId) => [.. Evaluate().Samples.Where(s => s.SignalId == signalId)];

    public DerivedSignalSample Single(string signalId)
    {
        DerivedSignalSample[] samples = Of(signalId);
        Assert.That(samples, Has.Length.EqualTo(1), signalId);
        Assert.That(samples[0].IsAssessed, Is.EqualTo(samples[0].NotAssessedReason is null));
        return samples[0];
    }

    private static string TurbinePack(int level) => $$"""
        {
          "formatVersion": "ovl.vehicle-def.v1", "definitionId": "synthetic.turbine", "definitionVersion": "1",
          "manufacturer": "Synthetic", "model": "Car", "verificationStatus": "Candidate", "licenseNotice": "invented",
          "signals": [{
            "signalId": "transmission.turbine_speed", "displayName": "Invented turbine speed", "vehicleSystem": "Test",
            "serviceId": 33, "dataIdentifier": 1, "expectedMinPayloadBytes": 2, "byteOffset": 0, "byteLength": 2,
            "isSigned": false, "byteOrder": "BigEndian", "scale": 1, "offset": 0, "unit": "rpm",
            "sourceReference": "invented for this test", "level": {{level}}
          }]
        }
        """;
}
