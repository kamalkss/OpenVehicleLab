using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Offline synthetic observation source emitting both SAE J1979 OBD-II frames (ovl.obd.raw.v1) and
/// enhanced ISO 14229 UDS 0x19 / 0x22 frames (ovl.uds.raw.v1) for vertical-slice verification.
/// Never opens any physical port or claims real-vehicle compatibility.
/// </summary>
public sealed class SyntheticEnhancedDiagnosticSource : IObservationSource
{
    public const string ScenarioId = "uds-enhanced-workbench-demo";
    public const string ScenarioVersion = "1.0";
    public const string SourceId = "ovl.simulation.uds-enhanced-demo";
    public const string SourceVersion = "1.0.0";

    private readonly ulong _seed;
    private readonly SingleUseSourceGuard _guard = new();

    public SyntheticEnhancedDiagnosticSource(ulong seed = 202UL)
    {
        _seed = seed;
        Descriptor = new SourceDescriptor(
            new Provenance(
                EvidenceOrigin.Synthetic,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                SourceId,
                SourceVersion,
                generatorId: SourceId,
                generatorVersion: SourceVersion,
                scenarioId: ScenarioId,
                scenarioVersion: ScenarioVersion,
                scenarioContentHash: null,
                seed: seed),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: null);
    }

    public SourceDescriptor Descriptor { get; }

    public static VehicleApplicabilityProfile CreateSyntheticVehicleProfile() =>
        new(
            profileId: "ovl-synthetic-demo-syn2500",
            profileVersion: "1.0.0",
            manufacturer: "OpenVehicleLab Synthetic",
            model: "Demo Sedan (Synthetic)",
            modelYear: 2012,
            market: "UK",
            engine: "SYN-2500",
            transmission: "Synthetic-6AT",
            ecuIdentity: "7E8",
            calibration: null,
            diagnosticProtocol: "Synthetic-UDS-Demo",
            isVerified: false);

    public static VehicleDefinitionPack CreateSyntheticDemoPack() =>
        new(
            VehicleDefinitionPack.SupportedFormatVersion,
            "ovl.synthetic.demo-sedan-syn2500",
            "1.0.0",
            Manufacturer: "OpenVehicleLab Synthetic",
            Model: "Demo Sedan (Synthetic)",
            Generation: "SYN-GEN1",
            ModelYearMin: 2010,
            ModelYearMax: 2015,
            Market: "UK",
            Engine: "SYN-2500",
            EcuIdentity: "7E8",
            CalibrationRestriction: null,
            DiagnosticProtocol: "Synthetic-UDS-Demo",
            VehicleDefinitionVerificationStatus.SyntheticFixture,
            LicenseNotice: "Independently authored synthetic fixture for offline OpenVehicleLab UDS verification (not real OEM or Lexus data).",
            Signals:
            [
                new VehicleSignalDefinition(
                    "uds.vvt_intake_cam_actual",
                    "VVT Intake Cam Actual Phase (Synthetic)",
                    "Enhanced & Manufacturer Specific",
                    0x22,
                    0x1001,
                    ExpectedMinPayloadBytes: 2,
                    ByteOffset: 0,
                    ByteLength: 2,
                    BitOffset: null,
                    BitLength: null,
                    IsSigned: true,
                    VehicleSignalByteOrder.BigEndian,
                    Scale: 0.1m,
                    Offset: 0m,
                    Unit: "deg",
                    SourceReference: "OVL Synthetic Enhanced UDS Specification (DID 0x1001, signed 16-bit BE * 0.1 deg)",
                    VehicleDefinitionVerificationStatus.SyntheticFixture,
                    ExpectedExamples:
                    [
                        new("621001007D", 12.5m, "+125 * 0.1 = +12.5 deg"),
                        new("621001FFEC", -2.0m, "-20 * 0.1 = -2.0 deg"),
                    ]) { Level = 3 },
                new VehicleSignalDefinition(
                    "uds.hp_fuel_rail_target",
                    "High-Pressure Fuel Rail Target (Synthetic)",
                    "Enhanced & Manufacturer Specific",
                    0x22,
                    0x1002,
                    ExpectedMinPayloadBytes: 2,
                    ByteOffset: 0,
                    ByteLength: 2,
                    BitOffset: null,
                    BitLength: null,
                    IsSigned: false,
                    VehicleSignalByteOrder.BigEndian,
                    Scale: 10m,
                    Offset: 0m,
                    Unit: "kPa",
                    SourceReference: "OVL Synthetic Enhanced UDS Specification (DID 0x1002, unsigned 16-bit BE * 10 kPa)",
                    VehicleDefinitionVerificationStatus.SyntheticFixture,
                    ExpectedExamples:
                    [
                        new("62100201F4", 5000m, "500 * 10 = 5000 kPa"),
                        new("62100204B0", 12000m, "1200 * 10 = 12000 kPa"),
                    ]) { Level = 3 },
            ]);

    public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
    {
        _guard.ThrowIfDisposed();
        return ReadCoreAsync(cancellationToken, CancellationToken.None);
    }

    public ValueTask DisposeAsync()
    {
        _guard.MarkDisposed();
        return ValueTask.CompletedTask;
    }

    private async IAsyncEnumerable<SourceEvent> ReadCoreAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken,
        CancellationToken _unused)
    {
        await Task.Yield();
        long seq = (long)(_seed % 10_000UL) * 100L;

        var seg1 = new ClockSegment(1, "uds-enhanced-demo-boot1", "synthetic-monotonic", 1_000_000);
        yield return new ClockSegmentAnnouncement(seg1);

        // Capability bitmaps & UDS 0x19 02 DTC report (P0171 + unfamiliar 3-byte code 0x123456)
        yield return MakeObd(1, 0, "7E8", 0x01, 0x00, null, [0x41, 0x00, 0x18, 0x3B, 0x80, 0x00], ++seq);
        yield return MakeUds(1, 50_000, "7E8", 0x19, 0x02, null, [0x59, 0x02, 0xFF, 0x01, 0x71, 0x00, 0x09, 0x12, 0x34, 0x56, 0x08], ++seq);

        // t = 0.0 s OBD + UDS time-series point 1
        yield return MakeObd(1, 100_000, "7E8", 0x01, 0x0C, null, [0x41, 0x0C, 0x0C, 0x80], ++seq); // 800 rpm
        yield return MakeObd(1, 120_000, "7E8", 0x01, 0x05, null, [0x41, 0x05, 0x7E], ++seq); // 86 degC
        yield return MakeObd(1, 140_000, "7E8", 0x01, 0x06, null, [0x41, 0x06, 0x98], ++seq); // STFT B1 +18.75%
        yield return MakeObd(1, 150_000, "7E8", 0x01, 0x07, null, [0x41, 0x07, 0x8D], ++seq); // LTFT B1 +10.16%
        yield return MakeObd(1, 160_000, "7E8", 0x01, 0x42, null, [0x41, 0x42, 0x36, 0x4C], ++seq); // 13.90 V
        yield return MakeUds(1, 180_000, "7E8", 0x22, null, 0x1001, [0x62, 0x10, 0x01, 0x00, 0x32], ++seq); // +5.0 deg
        yield return MakeUds(1, 190_000, "7E8", 0x22, null, 0x1002, [0x62, 0x10, 0x02, 0x01, 0xF4], ++seq); // 5000 kPa

        // t = 1.0 s point 2
        cancellationToken.ThrowIfCancellationRequested();
        yield return MakeObd(1, 1_100_000, "7E8", 0x01, 0x0C, null, [0x41, 0x0C, 0x1F, 0x40], ++seq); // 2000 rpm
        yield return MakeObd(1, 1_140_000, "7E8", 0x01, 0x06, null, [0x41, 0x06, 0x94], ++seq); // STFT B1 +15.625%
        yield return MakeUds(1, 1_180_000, "7E8", 0x22, null, 0x1001, [0x62, 0x10, 0x01, 0x00, 0x7D], ++seq); // +12.5 deg
        yield return MakeUds(1, 1_190_000, "7E8", 0x22, null, 0x1002, [0x62, 0x10, 0x02, 0x03, 0x20], ++seq); // 8000 kPa

        // t = 2.0 s point 3
        cancellationToken.ThrowIfCancellationRequested();
        yield return MakeObd(1, 2_100_000, "7E8", 0x01, 0x0C, null, [0x41, 0x0C, 0x2B, 0xC0], ++seq); // 2800 rpm
        yield return MakeObd(1, 2_140_000, "7E8", 0x01, 0x06, null, [0x41, 0x06, 0x8E], ++seq); // STFT B1 +10.9375%
        yield return MakeUds(1, 2_180_000, "7E8", 0x22, null, 0x1001, [0x62, 0x10, 0x01, 0xFF, 0xEC], ++seq); // -2.0 deg
        yield return MakeUds(1, 2_190_000, "7E8", 0x22, null, 0x1002, [0x62, 0x10, 0x02, 0x04, 0xB0], ++seq); // 12000 kPa
    }

    private static RawObservationEvent MakeObd(
        int segId,
        long ticks,
        string ecu,
        byte service,
        byte? pid,
        byte? frame,
        byte[] payload,
        long seq)
    {
        OwnedBytes encoded = new ObdRawEnvelopeV1(
            ObdRawPayloadKind.CompleteApplicationPayload,
            ProvenanceVerification.SyntheticDeclared,
            ecu,
            service,
            pid,
            frame,
            $"synthetic-can-ecu:{ecu}",
            [.. payload]).Encode();

        return new RawObservationEvent(new ClockTimestamp(segId, ticks), encoded, "obd/raw/synthetic", seq);
    }

    private static RawObservationEvent MakeUds(
        int segId,
        long ticks,
        string ecu,
        byte service,
        byte? subFunc,
        ushort? identifier16,
        byte[] payload,
        long seq)
    {
        OwnedBytes encoded = new EnhancedDiagnosticRawEnvelopeV1(
            ObdRawPayloadKind.CompleteApplicationPayload,
            ProvenanceVerification.SyntheticDeclared,
            ecu,
            service,
            subFunc,
            identifier16,
            $"synthetic-uds-ecu:{ecu}",
            [.. payload]).Encode();

        return new RawObservationEvent(new ClockTimestamp(segId, ticks), encoded, "uds/raw/synthetic", seq);
    }
}
