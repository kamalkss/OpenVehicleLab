using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class ObdPidDecoderTests
{
    [Test]
    public void DecodeResponseAccuratelyDecodesExpandedCatalogIncludingValidZero()
    {
        DecodedDiagnosticMeasurement load = ObdPidDecoder.DecodeResponse([0x41, 0x04, 0x80], "7E8");
        DecodedDiagnosticMeasurement stftZero = ObdPidDecoder.DecodeResponse([0x41, 0x06, 0x80], "7E8");
        DecodedDiagnosticMeasurement fuelPres = ObdPidDecoder.DecodeResponse([0x41, 0x0A, 0x40], "7E8");
        DecodedDiagnosticMeasurement map = ObdPidDecoder.DecodeResponse([0x41, 0x0B, 0x65], "7E8");
        DecodedDiagnosticMeasurement vssZero = ObdPidDecoder.DecodeResponse([0x41, 0x0D, 0x00], "7E8");
        DecodedDiagnosticMeasurement timing = ObdPidDecoder.DecodeResponse([0x41, 0x0E, 0x94], "7E8");
        DecodedDiagnosticMeasurement tps = ObdPidDecoder.DecodeResponse([0x41, 0x11, 0xFF], "7E8");
        DecodedDiagnosticMeasurement runTime = ObdPidDecoder.DecodeResponse([0x41, 0x1F, 0x01, 0x2C], "7E8");
        DecodedDiagnosticMeasurement baro = ObdPidDecoder.DecodeResponse([0x41, 0x33, 0x65], "7E8");
        DecodedDiagnosticMeasurement voltage = ObdPidDecoder.DecodeResponse([0x41, 0x42, 0x37, 0x2D], "7E8");
        DecodedDiagnosticMeasurement ambient = ObdPidDecoder.DecodeResponse([0x41, 0x46, 0x3A], "7E8");
        DecodedDiagnosticMeasurement oilTemp = ObdPidDecoder.DecodeResponse([0x41, 0x5C, 0x84], "7E8");

        Assert.That(load.Value, Is.EqualTo(new FixedPointValue(5020, -2)));
        Assert.That(stftZero.Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(stftZero.Value, Is.EqualTo(new FixedPointValue(0, -5)));
        Assert.That(fuelPres.Value, Is.EqualTo(new FixedPointValue(192, 0)));
        Assert.That(map.Value, Is.EqualTo(new FixedPointValue(101, 0)));
        Assert.That(vssZero.Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(vssZero.Value, Is.EqualTo(new FixedPointValue(0, 0)));
        Assert.That(timing.Value, Is.EqualTo(new FixedPointValue(100, -1)));
        Assert.That(tps.EntityKind, Is.EqualTo(DiagnosticEntityKind.ActuatorFeedback));
        Assert.That(tps.Value, Is.EqualTo(new FixedPointValue(10000, -2)));
        Assert.That(runTime.Value, Is.EqualTo(new FixedPointValue(300, 0)));
        Assert.That(baro.Value, Is.EqualTo(new FixedPointValue(101, 0)));
        Assert.That(voltage.Value, Is.EqualTo(new FixedPointValue(14125, -3)));
        Assert.That(ambient.Value, Is.EqualTo(new FixedPointValue(18, 0)));
        Assert.That(oilTemp.Value, Is.EqualTo(new FixedPointValue(92, 0)));
    }

    [Test]
    public void DecodeResponseEnforcesRequestResponseCorrelationAndNrcSemantics()
    {
        DecodedDiagnosticMeasurement wrongPid = ObdPidDecoder.DecodeResponse([0x41, 0x0C, 0x0D, 0x48], "7E8", expectedPid: 0x05, expectedService: 0x01);
        DecodedDiagnosticMeasurement wrongService = ObdPidDecoder.DecodeResponse([0x42, 0x05, 0x00, 0x7D], "7E8", expectedPid: 0x05, expectedService: 0x01);
        DecodedDiagnosticMeasurement wrongFrame = ObdPidDecoder.DecodeResponse([0x42, 0x05, 0x01, 0x7D], "7E8", expectedPid: 0x05, expectedService: 0x02, expectedFrame: 0x00);
        DecodedDiagnosticMeasurement wrongNegService = ObdPidDecoder.DecodeResponse([0x7F, 0x09, 0x12], "7E8", expectedPid: 0x05, expectedService: 0x01);
        DecodedDiagnosticMeasurement responsePending = ObdPidDecoder.DecodeResponse([0x7F, 0x01, 0x78], "7E8", expectedPid: 0x05, expectedService: 0x01);
        DecodedDiagnosticMeasurement conditionsNotCorrect = ObdPidDecoder.DecodeResponse([0x7F, 0x01, 0x22], "7E8", expectedPid: 0x05, expectedService: 0x01);
        DecodedDiagnosticMeasurement supportedUndecoded = ObdPidDecoder.DecodeResponse([0x41, 0x14, 0x80, 0xFF], "7E8", declaredAvailability: CapabilityAvailability.Supported);

        Assert.That(wrongPid.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnrelatedResponse));
        Assert.That(wrongPid.Value, Is.Null);
        Assert.That(wrongPid.RawResponseHex, Is.EqualTo("410C0D48"));

        Assert.That(wrongService.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnrelatedResponse));
        Assert.That(wrongService.Value, Is.Null);

        Assert.That(wrongFrame.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnrelatedResponse));
        Assert.That(wrongFrame.Value, Is.Null);

        Assert.That(wrongNegService.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnrelatedResponse));
        Assert.That(responsePending.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.ResponsePending));
        Assert.That(conditionsNotCorrect.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.NegativeResponse));

        Assert.That(supportedUndecoded.Availability, Is.EqualTo(CapabilityAvailability.Supported));
        Assert.That(supportedUndecoded.Validity, Is.EqualTo(SampleValidity.Missing));
        Assert.That(supportedUndecoded.Value, Is.Null);
    }

    [Test]
    public void MonitorStatusFreezeFrameDtcAndService06RawResultsPreserveExactEvidence()
    {
        Assert.That(ObdMonitorStatus.TryParse([0x41, 0x01, 0x81, 0x07, 0x65, 0x00], "7E8", out ObdMonitorStatus? status, out _), Is.True);
        Assert.That(status!.MilOn, Is.True);
        Assert.That(status.ConfirmedDtcCount, Is.EqualTo(1));

        Assert.That(ObdPidDecoder.TryDecodeFreezeFrameDtc([0x42, 0x02, 0x00, 0x01, 0x71], "7E8", out byte frame, out ParsedDiagnosticTroubleCode? ffDtc, out _), Is.True);
        Assert.That(frame, Is.EqualTo((byte)0));
        Assert.That(ffDtc!.DisplayCode, Is.EqualTo("P0171"));
        Assert.That(ffDtc.HasFreezeFrameReference, Is.True);

        Assert.That(ObdMonitorTestResult.TryParseResponse([0x46, 0x01, 0x01, 0x0A, 0x00, 0x64, 0x00, 0x00, 0x00, 0xC8], "7E8", out ImmutableArray<ObdMonitorTestResult> s06, out _), Is.True);
        Assert.That(s06, Has.Length.EqualTo(1));
        Assert.That(s06[0].MonitorId, Is.EqualTo((byte)0x01));
        Assert.That(s06[0].TestId, Is.EqualTo((byte)0x01));
        Assert.That(s06[0].UnitAndScalingId, Is.EqualTo((byte)0x0A));
        Assert.That(s06[0].RawTestValue, Is.EqualTo((ushort)100));
        Assert.That(s06[0].RawMaxLimit, Is.EqualTo((ushort)200));
    }
}
