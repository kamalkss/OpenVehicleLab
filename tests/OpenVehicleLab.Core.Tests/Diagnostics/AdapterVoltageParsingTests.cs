using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class AdapterVoltageParsingTests
{
    [TestCase("12.4V", "124e-1")]
    [TestCase("12.4 V", "124e-1")]
    [TestCase("12.4v", "124e-1")]
    [TestCase("12.4 v", "124e-1")]
    [TestCase("13V", "13e0")]
    [TestCase("13 V", "13e0")]
    [TestCase("ATRV\r12.4 V\r\r>", "124e-1")]
    public void AdaptersWriteTheUnitInSeveralWays(string reply, string expected)
    {
        Assert.That(AdapterVoltageRecord.TryParse(reply, out var volts), Is.True);
        Assert.That(volts.ToString(), Is.EqualTo(expected));
    }

    [TestCase("0.0 V")]
    [TestCase("25.0 V")]
    [TestCase("12.456 V")]
    [TestCase("-12.0 V")]
    [TestCase("12 4 V")]
    [TestCase("12.4 mV")]
    [TestCase("V")]
    [TestCase("NO DATA")]
    public void AnythingElseIsNoVoltage(string reply) => Assert.That(AdapterVoltageRecord.TryParse(reply, out _), Is.False);
}
