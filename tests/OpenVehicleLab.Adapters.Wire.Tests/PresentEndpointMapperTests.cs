using NUnit.Framework;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// SB05 rows 5.1 and 5.2: the decision logic on top of the present-device list, driven with fake data only.
/// Nothing here enumerates real devices or touches a serial API.
/// </summary>
[TestFixture]
public sealed class PresentEndpointMapperTests
{
    private const string Serial = @"USB\VID_1234&PID_0001\SYNTH0001";
    private const long Arrival1 = 133_000_000_000_000_000;
    private const long Arrival2 = 133_000_000_000_000_001;

    private static PresentPortDevice Present(string port, string instanceId, long? arrival = Arrival1, string? parent = null, long? parentArrival = null) =>
        new(port, instanceId, arrival, parent, parentArrival);

    [Test]
    public void PresentDeviceWithRealUsbSerialGetsThatIdentityAndAnArrivalStamp()
    {
        EndpointSnapshot endpoint = PresentEndpointMapper.Map([Present("COM9", Serial)]).Single();
        Assert.That(endpoint.PortName, Is.EqualTo("COM9"));
        Assert.That(endpoint.DeviceIdentity, Is.EqualTo(Serial));
        Assert.That(endpoint.ArrivalStamp, Is.Not.Empty);
    }

    [TestCase(@"USB\VID_1234&PID_0001\5&2A3B4C5D&0&2", Description = "location-derived instance id")]
    [TestCase(@"USB\VID_1234&PID_0001\6&1&0&3", Description = "location-derived instance id, short")]
    [TestCase(@"USB\VID_1234&PID_0001\", Description = "empty serial segment")]
    [TestCase(@"USB\VID_1234&PID_0001", Description = "no instance segment")]
    [TestCase(@"USB\VID_1234\SYNTH0001", Description = "no product id")]
    [TestCase(@"FTDIBUS\VID_0403+PID_6001+SYNTH0001A\0000", Description = "not a USB composite-bus id")]
    [TestCase(@"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&0000\7&1&0&000000000000_C00000000", Description = "bluetooth")]
    [TestCase(@"ROOT\PORTS\0000", Description = "root enumerated")]
    [TestCase("", Description = "empty")]
    public void InstanceIdWithoutARealUsbSerialGivesNoIdentity(string instanceId)
    {
        EndpointSnapshot endpoint = PresentEndpointMapper.Map([Present("COM9", instanceId)]).Single();
        Assert.That(endpoint.DeviceIdentity, Is.Null);
        Assert.That(PresentEndpointMapper.TryGetUsbSerialIdentity(instanceId), Is.Null);
    }

    [Test]
    public void LocationDerivedIdentityIsDeniedAsIdentityUnavailable()
    {
        EndpointSnapshot endpoint = PresentEndpointMapper.Map([Present("COM9", @"USB\VID_1234&PID_0001\5&2A3B4C5D&0&2")]).Single();
        OpenDecision decision = OpenAuthorizer.Evaluate(PolicyFor(@"USB\VID_1234&PID_0001\5&2A3B4C5D&0&2"), OpenScope.SyntheticUsb, "b", Now, "COM9", [endpoint], TimeSpan.Zero);
        Assert.That(decision.Reason, Is.EqualTo(OpenDenialReason.IdentityUnavailable));
    }

    [Test]
    public void CompositeInterfaceUsesTheParentDeviceSerial()
    {
        PresentPortDevice child = Present("COM9", @"USB\VID_1234&PID_0001&MI_00\7&AAAA&0&0000", Arrival1, Serial, Arrival2);
        EndpointSnapshot endpoint = PresentEndpointMapper.Map([child]).Single();
        Assert.That(endpoint.DeviceIdentity, Is.EqualTo(Serial));
        // Both the interface's and the parent's arrival take part, so either one re-arriving changes the stamp.
        Assert.That(PresentEndpointMapper.Map([child with { LastArrivalFileTime = Arrival2 }]).Single().ArrivalStamp, Is.Not.EqualTo(endpoint.ArrivalStamp));
        Assert.That(PresentEndpointMapper.Map([child with { ParentLastArrivalFileTime = Arrival1 }]).Single().ArrivalStamp, Is.Not.EqualTo(endpoint.ArrivalStamp));
    }

    [Test]
    public void CompositeInterfaceWithoutAUsableParentGivesNoIdentity()
    {
        const string child = @"USB\VID_1234&PID_0001&MI_00\7&AAAA&0&0000";
        Assert.That(PresentEndpointMapper.Map([Present("COM9", child)]).Single().DeviceIdentity, Is.Null, "no parent");
        Assert.That(PresentEndpointMapper.Map([Present("COM9", child, Arrival1, @"USB\VID_1234&PID_0001\5&1&0&1", Arrival1)]).Single().DeviceIdentity, Is.Null, "location-derived parent");
        Assert.That(PresentEndpointMapper.Map([Present("COM9", child, Arrival1, @"ROOT\HUB\0", Arrival1)]).Single().DeviceIdentity, Is.Null, "non-USB parent");
    }

    [Test]
    public void PlainDeviceDoesNotBorrowItsParentIdentity() =>
        Assert.That(PresentEndpointMapper.Map([Present("COM9", @"USB\VID_1234&PID_0001\5&1&0&1", Arrival1, Serial, Arrival1)]).Single().DeviceIdentity, Is.Null);

    [Test]
    public void IdentityStringKeepsThePreviousFormatSoExistingGrantsStillMatch() =>
        Assert.That(PresentEndpointMapper.TryGetUsbSerialIdentity(@"USB\VID_303A&PID_1001\ABCDEF012345"), Is.EqualTo(@"USB\VID_303A&PID_1001\ABCDEF012345"));

    // 5.2
    [Test]
    public void MissingArrivalTimeGivesAnEmptyStampWhichTheAuthorizerDenies()
    {
        EndpointSnapshot endpoint = PresentEndpointMapper.Map([Present("COM9", Serial, arrival: null)]).Single();
        Assert.That(endpoint.ArrivalStamp, Is.Empty);
        Assert.That(OpenAuthorizer.Evaluate(PolicyFor(Serial), OpenScope.SyntheticUsb, "b", Now, "COM9", [endpoint], TimeSpan.Zero).Reason,
            Is.EqualTo(OpenDenialReason.ArrivalUnavailable));
    }

    [Test]
    public void MissingParentArrivalOnACompositeInterfaceGivesAnEmptyStamp() =>
        Assert.That(
            PresentEndpointMapper.Map([Present("COM9", @"USB\VID_1234&PID_0001&MI_00\7&AAAA&0&0000", Arrival1, Serial, null)]).Single().ArrivalStamp,
            Is.Empty);

    [Test]
    public void SamePortAndIdentityWithANewArrivalTimeIsNotTheSameArrival()
    {
        EndpointSnapshot first = PresentEndpointMapper.Map([Present("COM9", Serial, Arrival1)]).Single();
        EndpointSnapshot replugged = PresentEndpointMapper.Map([Present("COM9", Serial, Arrival2)]).Single();
        Assert.That(replugged.PortName, Is.EqualTo(first.PortName));
        Assert.That(replugged.DeviceIdentity, Is.EqualTo(first.DeviceIdentity));
        Assert.That(OpenAuthorizer.IsSameArrival(first, first with { }), Is.True);
        Assert.That(OpenAuthorizer.IsSameArrival(first, replugged), Is.False);
    }

    [Test]
    public void ReplugBetweenAuthorizationAndOpenIsDeniedByTheGate()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ovl-sb05-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, OpenPolicyLocation.FileName);
            File.WriteAllText(path,
                "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[{\"scope\":\"SyntheticUsb\",\"role\":\"UsbCaptureBridge\",\"deviceIdentity\":\"" + Serial.Replace("\\", "\\\\", StringComparison.Ordinal) +
                "\",\"buildId\":\"b\",\"reviewedBy\":\"synthetic-reviewer\",\"issuedUtc\":\"2030-01-01T11:00:00Z\",\"expiresUtc\":\"2030-01-01T13:00:00Z\"}]}");
            var catalog = new ScriptedCatalog(
                PresentEndpointMapper.Map([Present("COM9", Serial, Arrival1)]),
                PresentEndpointMapper.Map([Present("COM9", Serial, Arrival2)]));
            var services = new PhysicalOpenServices(path, catalog, new NeverFactory(), () => Now, "b");
            OpenDecision first = PhysicalOpenGate.Authorize(services, OpenScope.SyntheticUsb, "COM9", TimeSpan.Zero);
            Assert.That(first.IsAllowed, Is.True, first.Message);
            OpenDecision again = PhysicalOpenGate.Revalidate(services, OpenScope.SyntheticUsb, first.Endpoint!, TimeSpan.Zero);
            Assert.That(again.Reason, Is.EqualTo(OpenDenialReason.ArrivalChanged));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // 5.1: two present entries for one port must never be resolved by picking one.
    [Test]
    public void TwoPresentDevicesClaimingOnePortStayTwoEndpointsAndAreAmbiguous()
    {
        IReadOnlyList<EndpointSnapshot> mapped = PresentEndpointMapper.Map(
        [
            Present("COM9", Serial),
            Present("COM9", @"USB\VID_1234&PID_0001\SYNTH0002"),
        ]);
        Assert.That(mapped, Has.Count.EqualTo(2));
        Assert.That(OpenAuthorizer.Evaluate(PolicyFor(Serial), OpenScope.SyntheticUsb, "b", Now, "COM9", mapped, TimeSpan.Zero).Reason,
            Is.EqualTo(OpenDenialReason.EndpointAmbiguous));
    }

    [Test]
    public void OneDeviceReportedOnTwoPortsIsAmbiguous()
    {
        IReadOnlyList<EndpointSnapshot> mapped = PresentEndpointMapper.Map([Present("COM9", Serial), Present("COM10", Serial)]);
        Assert.That(OpenAuthorizer.Evaluate(PolicyFor(Serial), OpenScope.SyntheticUsb, "b", Now, "COM9", mapped, TimeSpan.Zero).Reason,
            Is.EqualTo(OpenDenialReason.EndpointAmbiguous));
    }

    [Test]
    public void OnlyPresentDevicesAreEnumerated()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Ignore("The Windows reader exists only on Windows.");
            return;
        }

        // 0x2 is DIGCF_PRESENT from the Windows SDK, written out so this does not just compare a constant with itself.
        Assert.That(SetupApiPortReader.ClassDevsFlags, Is.EqualTo(0x2u), "the reader must ask Windows for present devices only, never the registry history");
    }

    [Test]
    public void EmptyListGivesNoEndpoints() =>
        Assert.That(PresentEndpointMapper.Map([]), Is.Empty);

    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static OpenPolicy PolicyFor(string identity) =>
        OpenPolicy.Parse(
            "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[{\"scope\":\"SyntheticUsb\",\"role\":\"UsbCaptureBridge\",\"deviceIdentity\":\"" + identity.Replace("\\", "\\\\", StringComparison.Ordinal) +
            "\",\"buildId\":\"b\",\"reviewedBy\":\"synthetic-reviewer\",\"issuedUtc\":\"2030-01-01T11:00:00Z\",\"expiresUtc\":\"2030-01-01T13:00:00Z\"}]}");

    private sealed class ScriptedCatalog(params IReadOnlyList<EndpointSnapshot>[] perCall) : IEndpointCatalog
    {
        private int _calls;

        public IReadOnlyList<EndpointSnapshot> Snapshot() => perCall[Math.Min(_calls++, perCall.Length - 1)];
    }

    private sealed class NeverFactory : ITransportFactory
    {
        public IOpenableTransport Create(string portName, int readBufferSize, int writeBufferSize) =>
            throw new InvalidOperationException("The gate-level test must never construct a transport.");
    }
}
