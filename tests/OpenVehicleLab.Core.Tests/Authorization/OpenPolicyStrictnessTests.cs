using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Core.Tests.Authorization;

/// <summary>SB05 rows 5.4 and 5.6: the policy file is strict, conflicts invalidate it, and expiry has a default.</summary>
[TestFixture]
public sealed class OpenPolicyStrictnessTests
{
    private const string Build = "build-a";
    private const string Device = "synthetic-device-1";

    private static string GrantJson(
        string scope = "SyntheticUsb",
        string role = "UsbCaptureBridge",
        string device = Device,
        string build = Build,
        string issued = "2030-01-01T11:00:00Z",
        string? expires = "2030-01-01T12:00:00Z",
        string extra = "") =>
        "{\"scope\":\"" + scope + "\",\"role\":\"" + role + "\",\"deviceIdentity\":\"" + device + "\",\"buildId\":\"" + build + "\"," +
        "\"reviewedBy\":\"synthetic-reviewer\",\"issuedUtc\":\"" + issued + "\"" +
        (expires is null ? string.Empty : ",\"expiresUtc\":\"" + expires + "\"") + extra + "}";

    private static string FileJson(params string[] grants) =>
        "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[" + string.Join(",", grants) + "]}";

    // 5.4: conflicting grants.
    [Test]
    public void CaptureAndLogOnlyForTheSameScopeDeviceAndBuildInvalidateTheWholeFile()
    {
        OpenPolicy policy = OpenPolicy.Parse(FileJson(GrantJson(role: "UsbCaptureBridge"), GrantJson(role: "UartLogBridge")));
        Assert.That(policy.IsLoaded, Is.False);
        Assert.That(policy.Failure, Is.EqualTo(OpenDenialReason.PolicyInvalid));
        Assert.That(policy.Grants, Is.Empty, "an invalid file must not leave any grant usable");
    }

    [Test]
    public void ConflictIsFoundEvenWhenTheOtherGrantsAreFineAndWhenCaseDiffers()
    {
        string other = GrantJson(scope: "G1CanListenOnly", device: "synthetic-device-2");
        string caseVariant = GrantJson(role: "UartLogBridge", device: Device.ToUpperInvariant(), build: Build.ToUpperInvariant());
        Assert.That(OpenPolicy.Parse(FileJson(other, GrantJson(), caseVariant)).IsLoaded, Is.False);
    }

    [Test]
    public void IdenticalDuplicateGrantIsAlsoAConflict() =>
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(), GrantJson())).IsLoaded, Is.False);

    [Test]
    public void GrantsThatDifferInScopeDeviceOrBuildAreNotConflicts()
    {
        OpenPolicy policy = OpenPolicy.Parse(FileJson(
            GrantJson(),
            GrantJson(scope: "G1CanListenOnly"),
            GrantJson(device: "synthetic-device-2"),
            GrantJson(build: "build-b", role: "UartLogBridge")));
        Assert.That(policy.IsLoaded, Is.True);
        Assert.That(policy.Grants, Has.Count.EqualTo(4));
    }

    // Combined or numbered names would otherwise add up to a scope nobody wrote.
    [TestCase("G1CanListenOnly, G3BluetoothAdapter")]
    [TestCase("+4")]
    [TestCase("-0")]
    [TestCase(" SyntheticUsb")]
    [TestCase("NoSuchScope")]
    public void OnlyOneExactScopeNameIsAccepted(string scope) =>
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(scope: scope))).IsLoaded, Is.False);

    [Test]
    public void ACombinedRoleNameIsNotAccepted() =>
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(role: "UsbCaptureBridge, UartLogBridge"))).IsLoaded, Is.False);

    // 5.4: strict properties.
    [Test]
    public void DuplicateKeyInAGrantInvalidatesTheFile() =>
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(extra: ",\"scope\":\"G1CanListenOnly\""))).IsLoaded, Is.False);

    [Test]
    public void DuplicateKeyWithDifferentEscapingInvalidatesTheFile() =>
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(extra: ",\"sc\\u006fpe\":\"SyntheticUsb\""))).IsLoaded, Is.False);

    [Test]
    public void DuplicateKeyAtTheRootInvalidatesTheFile() =>
        Assert.That(OpenPolicy.Parse("{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[],\"grants\":[" + GrantJson() + "]}").IsLoaded, Is.False);

    [Test]
    public void DuplicateRootSchemaInvalidatesTheFile() =>
        Assert.That(OpenPolicy.Parse("{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[]}").IsLoaded, Is.False);

    [Test]
    public void UnknownPropertyInAGrantInvalidatesTheFile() =>
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(extra: ",\"comment\":\"x\""))).IsLoaded, Is.False);

    [Test]
    public void DifferentlyCasedPropertyNameIsUnknown() =>
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(extra: ",\"Role\":\"UsbCaptureBridge\""))).IsLoaded, Is.False);

    [Test]
    public void UnknownPropertyAtTheRootInvalidatesTheFile() =>
        Assert.That(OpenPolicy.Parse("{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[],\"note\":1}").IsLoaded, Is.False);

    [Test]
    public void NonStringExpiryIsInvalid()
    {
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(expires: null, extra: ",\"expiresUtc\":null"))).IsLoaded, Is.False);
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(expires: null, extra: ",\"expiresUtc\":12345"))).IsLoaded, Is.False);
    }

    // 5.6: default lifetime.
    [Test]
    public void OmittedExpiryDefaultsToIssueTimePlusOneHour()
    {
        OpenPolicy policy = OpenPolicy.Parse(FileJson(GrantJson(expires: null)));
        Assert.That(policy.IsLoaded, Is.True);
        Assert.That(policy.Grants[0].ExpiresUtc - policy.Grants[0].IssuedUtc, Is.EqualTo(TimeSpan.FromHours(1)));
        Assert.That(OpenPolicy.DefaultGrantLifetime, Is.EqualTo(TimeSpan.FromHours(1)));
    }

    [Test]
    public void DefaultedGrantEndsExactlyOneHourAfterIssue()
    {
        OpenPolicy policy = OpenPolicy.Parse(FileJson(GrantJson(expires: null)));
        var issued = new DateTimeOffset(2030, 1, 1, 11, 0, 0, TimeSpan.Zero);
        EndpointSnapshot[] endpoints = [new("COM9", Device, "a1")];
        OpenDecision justBefore = OpenAuthorizer.Evaluate(policy, OpenScope.SyntheticUsb, Build, issued.AddMinutes(59).AddSeconds(59), "COM9", endpoints, TimeSpan.Zero);
        OpenDecision atBoundary = OpenAuthorizer.Evaluate(policy, OpenScope.SyntheticUsb, Build, issued.AddHours(1), "COM9", endpoints, TimeSpan.Zero);
        Assert.That(justBefore.IsAllowed, Is.True);
        Assert.That(atBoundary.Reason, Is.EqualTo(OpenDenialReason.Expired));
    }

    [Test]
    public void ExactlyTwentyFourHoursIsValidAndOneSecondMoreIsNot()
    {
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(expires: "2030-01-02T11:00:00Z"))).IsLoaded, Is.True);
        OpenPolicy tooLong = OpenPolicy.Parse(FileJson(GrantJson(expires: "2030-01-02T11:00:01Z")));
        Assert.That(tooLong.IsLoaded, Is.False);
        Assert.That(tooLong.Failure, Is.EqualTo(OpenDenialReason.PolicyInvalid));
    }

    [Test]
    public void ExplicitExpiryStillMustFollowIssueTime() =>
        Assert.That(OpenPolicy.Parse(FileJson(GrantJson(expires: "2030-01-01T11:00:00Z"))).IsLoaded, Is.False);
}
