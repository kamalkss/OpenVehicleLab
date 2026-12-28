using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class CarExtraReadTests
{
    [TestCase((byte)0x2F, "80", 5020, -2, "%")]
    [TestCase((byte)0x32, "FFF0", -400, -2, "Pa")]
    [TestCase((byte)0x3E, "1130", 4000, -1, "degC")]
    [TestCase((byte)0x43, "0080", 5020, -2, "%")]
    [TestCase((byte)0x48, "FF", 10000, -2, "%")]
    [TestCase((byte)0x4B, "80", 5020, -2, "%")]
    [TestCase((byte)0x5E, "001E", 150, -2, "L/h")]
    public void NewStandardValuesDecode(byte pid, string data, long coefficient, int exponent, string unit)
    {
        DecodedDiagnosticMeasurement decoded = ObdPidDecoder.DecodeResponse(
            Convert.FromHexString($"41{pid:X2}{data}"), "7E8", supportedPidMask: null, expectedPid: pid, expectedService: 0x01);

        Assert.Multiple(() =>
        {
            Assert.That(decoded.Value!.Value.Mantissa, Is.EqualTo(coefficient));
            Assert.That(decoded.Value.Value.ScaleExponent, Is.EqualTo(exponent));
            Assert.That(decoded.Unit, Is.EqualTo(unit));
        });
    }

    /// <summary>Every value the app may ask a car for must have something that can read the answer.</summary>
    [Test]
    public void EveryPolledValueHasADecoder()
    {
        byte[] bitEncoded = [0x01, 0x03]; // Read by their own status decoders.
        foreach (ElmApprovedOperation op in ElmOperationPolicy.PolledMeasurementOperations)
        {
            byte pid = op.ExpectedParameterId!.Value;
            Assert.That(
                bitEncoded.Contains(pid) || ObdOxygenSensorReading.IsOxygenSensorPid(pid) || ObdPidCatalog.TryGet(pid, out _),
                Is.True,
                op.OperationId);
        }
    }

    [Test]
    public void AppAndReadTableListTheSameRequests()
    {
        string[] fromApp = ElmOperationPolicy.AllAllowedOperations
            .Where(static o => !o.IsAdapterConfig).Select(static o => o.WireCommand).Order(StringComparer.Ordinal).ToArray();

        Assert.That(fromApp, Is.EqualTo(CarReadTable.Entries.Select(static e => e.RequestHex).Order(StringComparer.Ordinal).ToArray()));
    }

    [Test]
    public void TheVinIsNotRequestable()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("0902", out _), Is.False);
            Assert.That(CarReadTable.Entries.Where(static e => e.RequestHex.StartsWith("09", StringComparison.Ordinal)).Select(static e => e.RequestHex),
                Is.EquivalentTo(NonIdentifyingParts));
        });
    }

    private static readonly string[] NonIdentifyingParts = ["0900", "0904", "0906", "0908", "090A", "090B"];

    [Test]
    public void CalibrationIdIsReadAsTextOrNotAtAll()
    {
        byte[] good = [0x49, 0x04, 0x01, .. Encoding.ASCII.GetBytes("PRETEND-CAL-0001")];
        byte[] binary = [0x49, 0x04, 0x01, 0x01, .. new byte[15]];

        Assert.Multiple(() =>
        {
            Assert.That(ObdCalibrationId.TryParseResponse(good, "7E8", out var ids), Is.True);
            Assert.That(ids.Single().Value, Is.EqualTo("PRETEND-CAL-0001"));
            Assert.That(ObdCalibrationId.TryParseResponse(binary, "7E8", out _), Is.False);
            Assert.That(ObdCalibrationId.TryParseResponse(good.AsSpan(0, 10), "7E8", out _), Is.False);
        });
    }
}
