using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class CarReaderBlockedReplyTests
{
    [Test]
    public void ARequestTheReaderRefusesToRepeatIsNeverReadAsNoDataOrNoFaults()
    {
        ElmResponseParseResult result = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.ReadStoredDtcs, "BLOCKED AFTER TIMEOUT\r\r>");

        Assert.That(result.Status, Is.EqualTo(ElmResponseStatus.Stopped));
        Assert.That(result.ErrorDetail, Does.Contain("Connect again"));
        Assert.That(result.Responders, Is.Empty);
    }
}
