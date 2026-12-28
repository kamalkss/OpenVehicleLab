using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Core.Tests.Authorization;

[TestFixture]
public sealed class OpenAuthorizerTests
{
    private const string Build = "build-a";
    private const string Device = "synthetic-device-1";
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static OpenGrant Grant(
        OpenScope scope = OpenScope.SyntheticUsb,
        DeviceRole role = DeviceRole.UsbCaptureBridge,
        string device = Device,
        string build = Build,
        TimeSpan? start = null,
        TimeSpan? end = null) =>
        new(scope, role, device, build, Now + (start ?? TimeSpan.FromMinutes(-5)), Now + (end ?? TimeSpan.FromHours(1)), "synthetic-reviewer");

    private static OpenPolicy PolicyOf(params OpenGrant[] grants) => OpenPolicy.Parse(ToJson(grants));

    private static string ToJson(IEnumerable<OpenGrant> grants) =>
        "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[" + string.Join(",", grants.Select(g =>
            $"{{\"scope\":\"{g.Scope}\",\"role\":\"{g.Role}\",\"deviceIdentity\":\"{g.DeviceIdentity}\",\"buildId\":\"{g.BuildId}\"," +
            $"\"reviewedBy\":\"{g.ReviewedBy}\",\"issuedUtc\":\"{g.IssuedUtc:yyyy-MM-ddTHH:mm:ss}Z\",\"expiresUtc\":\"{g.ExpiresUtc:yyyy-MM-ddTHH:mm:ss}Z\"}}")) + "]}";

    private static EndpointSnapshot[] One(string port = "COM9", string? id = Device, string arrival = "a1") => [new(port, id, arrival)];

    private static OpenDecision Evaluate(OpenPolicy policy, OpenScope scope, params EndpointSnapshot[] endpoints) =>
        OpenAuthorizer.Evaluate(policy, scope, Build, Now, "COM9", endpoints, TimeSpan.Zero);

    private static OpenDecision EvaluateFor(OpenPolicy policy, TimeSpan duration, DateTimeOffset? now = null) =>
        OpenAuthorizer.Evaluate(policy, OpenScope.SyntheticUsb, Build, now ?? Now, "COM9", One(), duration);

    [Test]
    public void EveryScopeNamesItsRequiredRoleAndAnUnknownScopeHasNone()
    {
        foreach (OpenScope scope in Enum.GetValues<OpenScope>())
        {
            DeviceRole expected = scope is OpenScope.G3BluetoothAdapter or OpenScope.G3BluetoothRead
                ? DeviceRole.BluetoothSerial
                : scope is OpenScope.G3UsbObdAdapter or OpenScope.G3UsbObdRead or OpenScope.G4UsbObdEnhancedRead
                ? DeviceRole.UsbObdAdapter
                : scope is OpenScope.G3BleAdapter or OpenScope.G3BleRead or OpenScope.G4BleEnhancedRead
                ? DeviceRole.BluetoothLeGatt
                : scope is OpenScope.G3J2534Adapter or OpenScope.G3J2534Read or OpenScope.G4EnhancedRead
                ? DeviceRole.J2534PassThru
                : DeviceRole.UsbCaptureBridge;
            Assert.That(OpenAuthorizer.RequiredRole(scope), Is.EqualTo(expected), scope.ToString());
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => OpenAuthorizer.RequiredRole((OpenScope)999));
    }

    [Test]
    public void ValidGrantAllowsExactlyTheMatchingEndpoint()
    {
        OpenDecision decision = Evaluate(PolicyOf(Grant()), OpenScope.SyntheticUsb, One());
        Assert.That(decision.IsAllowed, Is.True);
        Assert.That(decision.Endpoint!.PortName, Is.EqualTo("COM9"));
    }

    [Test]
    public void MissingPolicyDeniesAndLockedPolicyNeverFallsBackToPermission()
    {
        OpenPolicy policy = OpenPolicy.Load(Path.Combine(Path.GetTempPath(), "ovl-sb05-" + Guid.NewGuid().ToString("N"), OpenPolicyLocation.FileName));
        Assert.That(policy.IsLoaded, Is.False);
        Assert.That(policy.Failure, Is.EqualTo(OpenDenialReason.PolicyMissing));
        Assert.That(Evaluate(policy, OpenScope.SyntheticUsb, One()).Reason, Is.EqualTo(OpenDenialReason.PolicyMissing));
    }

    [Test]
    public void PolicyInsideGitWorkingTreeIsLocked()
    {
        string inRepo = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "x.json");
        string root = Path.GetFullPath(inRepo);
        Assume.That(OpenPolicyLocation.IsInsideGitWorkingTree(root), Is.True, "tests run from a Git checkout");
        Assert.That(OpenPolicy.Load(root).Failure, Is.EqualTo(OpenDenialReason.PolicyInsideRepository));
    }

    [Test]
    public void ExpiredGrantDenies() =>
        Assert.That(Evaluate(PolicyOf(Grant(start: TimeSpan.FromHours(-2), end: TimeSpan.FromHours(-1))), OpenScope.SyntheticUsb, One()).Reason,
            Is.EqualTo(OpenDenialReason.Expired));

    [Test]
    public void FutureGrantDenies() =>
        Assert.That(Evaluate(PolicyOf(Grant(start: TimeSpan.FromHours(1), end: TimeSpan.FromHours(2))), OpenScope.SyntheticUsb, One()).Reason,
            Is.EqualTo(OpenDenialReason.NotYetValid));

    [Test]
    public void GrantLongerThanMaxLifetimeInvalidatesThePolicy() =>
        Assert.That(PolicyOf(Grant(end: TimeSpan.FromHours(30))).Failure, Is.EqualTo(OpenDenialReason.PolicyInvalid));

    [TestCase("")]
    [TestCase("not json")]
    [TestCase("{\"schema\":\"other\",\"grants\":[]}")]
    public void MalformedPolicyIsLocked(string json) =>
        Assert.That(OpenPolicy.Parse(json).IsLoaded, Is.False);

    [Test]
    public void BuildMismatchDenies() =>
        Assert.That(Evaluate(PolicyOf(Grant(build: "other-build")), OpenScope.SyntheticUsb, One()).Reason,
            Is.EqualTo(OpenDenialReason.BuildMismatch));

    [Test]
    public void IdentityMismatchDenies() =>
        Assert.That(Evaluate(PolicyOf(Grant()), OpenScope.SyntheticUsb, One(id: "someone-else")).Reason,
            Is.EqualTo(OpenDenialReason.IdentityMismatch));

    [Test]
    public void MissingIdentityDenies() =>
        Assert.That(Evaluate(PolicyOf(Grant()), OpenScope.SyntheticUsb, One(id: null)).Reason,
            Is.EqualTo(OpenDenialReason.IdentityUnavailable));

    [Test]
    public void SamePortClaimedTwiceIsAmbiguous() =>
        Assert.That(Evaluate(PolicyOf(Grant()), OpenScope.SyntheticUsb, [new("COM9", Device, "a"), new("COM9", "second", "b")]).Reason,
            Is.EqualTo(OpenDenialReason.EndpointAmbiguous));

    [Test]
    public void SameIdentityOnTwoPortsIsAmbiguous() =>
        Assert.That(Evaluate(PolicyOf(Grant()), OpenScope.SyntheticUsb, [new("COM9", Device, "a"), new("COM10", Device, "b")]).Reason,
            Is.EqualTo(OpenDenialReason.EndpointAmbiguous));

    [Test]
    public void AbsentPortDenies() =>
        Assert.That(Evaluate(PolicyOf(Grant()), OpenScope.SyntheticUsb, One(port: "COM3")).Reason,
            Is.EqualTo(OpenDenialReason.EndpointNotFound));

    [Test]
    public void LogOnlyBridgeIsNeverACaptureEndpoint() =>
        Assert.That(Evaluate(PolicyOf(Grant(role: DeviceRole.UartLogBridge)), OpenScope.SyntheticUsb, One()).Reason,
            Is.EqualTo(OpenDenialReason.LogOnlyEndpoint));

    [TestCase(OpenScope.SyntheticUsb, OpenScope.G1CanListenOnly)]
    [TestCase(OpenScope.G1CanListenOnly, OpenScope.SyntheticUsb)]
    [TestCase(OpenScope.SyntheticUsb, OpenScope.G2Reserved)]
    [TestCase(OpenScope.G1CanListenOnly, OpenScope.G2Reserved)]
    public void ScopesDoNotImplyOneAnother(OpenScope granted, OpenScope requested) =>
        Assert.That(Evaluate(PolicyOf(Grant(scope: granted)), requested, One()).Reason, Is.EqualTo(OpenDenialReason.ScopeNotGranted));

    [Test]
    public void ArrivalChangeIsDetected()
    {
        var before = new EndpointSnapshot("COM9", Device, "a1");
        Assert.That(OpenAuthorizer.IsSameArrival(before, before with { }), Is.True);
        Assert.That(OpenAuthorizer.IsSameArrival(before, before with { ArrivalStamp = "a2" }), Is.False);
        Assert.That(OpenAuthorizer.IsSameArrival(before, before with { DeviceIdentity = "other" }), Is.False);
    }

    [Test]
    public void DenialMessagesNeverEchoDeviceIdentity()
    {
        foreach (OpenDecision d in new[]
        {
            Evaluate(PolicyOf(Grant()), OpenScope.SyntheticUsb, One(id: "secret-id-value")),
            Evaluate(PolicyOf(Grant(role: DeviceRole.UartLogBridge)), OpenScope.SyntheticUsb, One()),
        })
        {
            Assert.That(d.Message, Does.Not.Contain("secret-id-value").And.Not.Contain(Device));
        }
    }

    // 5.2: a missing arrival stamp can never prove "same arrival", so it denies.
    [TestCase("")]
    [TestCase("   ")]
    public void MissingArrivalStampDenies(string stamp) =>
        Assert.That(Evaluate(PolicyOf(Grant()), OpenScope.SyntheticUsb, One(arrival: stamp)).Reason,
            Is.EqualTo(OpenDenialReason.ArrivalUnavailable));

    [Test]
    public void SamePortAndIdentityWithNewArrivalStampIsNotTheSameArrival()
    {
        var before = new EndpointSnapshot("COM9", Device, "133000000000000000");
        Assert.That(OpenAuthorizer.IsSameArrival(before, before with { ArrivalStamp = "133000000000000001" }), Is.False);
    }

    [Test]
    public void EmptyArrivalStampIsNeverTheSameArrivalEvenAgainstItself()
    {
        var empty = new EndpointSnapshot("COM9", Device, string.Empty);
        Assert.That(OpenAuthorizer.IsSameArrival(empty, empty with { }), Is.False);
    }

    // 5.5: the run must fit inside the grant, measured from now.
    [Test]
    public void RunLongerThanRemainingGrantTimeDenies()
    {
        OpenPolicy policy = PolicyOf(Grant(end: TimeSpan.FromSeconds(20)));
        Assert.That(EvaluateFor(policy, TimeSpan.FromSeconds(21)).Reason, Is.EqualTo(OpenDenialReason.DurationExceedsGrant));
        Assert.That(EvaluateFor(policy, TimeSpan.FromSeconds(300)).Reason, Is.EqualTo(OpenDenialReason.DurationExceedsGrant));
    }

    [Test]
    public void RunEndingExactlyAtExpiryIsAllowedAndOneTickLaterIsNot()
    {
        OpenPolicy policy = PolicyOf(Grant(end: TimeSpan.FromSeconds(20)));
        Assert.That(EvaluateFor(policy, TimeSpan.FromSeconds(20)).IsAllowed, Is.True);
        Assert.That(EvaluateFor(policy, TimeSpan.FromSeconds(20) + TimeSpan.FromTicks(1)).Reason, Is.EqualTo(OpenDenialReason.DurationExceedsGrant));
    }

    [Test]
    public void GrantThatExpiredBetweenStepsDeniesAsExpired()
    {
        OpenPolicy policy = PolicyOf(Grant(end: TimeSpan.FromMinutes(1)));
        Assert.That(EvaluateFor(policy, TimeSpan.FromSeconds(30), Now.AddSeconds(10)).IsAllowed, Is.True);
        Assert.That(EvaluateFor(policy, TimeSpan.FromSeconds(30), Now.AddMinutes(1)).Reason, Is.EqualTo(OpenDenialReason.Expired));
    }

    [Test]
    public void NegativeRunDurationIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EvaluateFor(PolicyOf(Grant()), TimeSpan.FromSeconds(-1)));

    [Test]
    public void DurationDenialNeverEchoesIdentity() =>
        Assert.That(EvaluateFor(PolicyOf(Grant(end: TimeSpan.FromSeconds(5))), TimeSpan.FromMinutes(5)).Message, Does.Not.Contain(Device));
}
