using NUnit.Framework;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>A grant names a role, but the device itself must be of that kind too. Fake device lists only.</summary>
[TestFixture]
public sealed class OpenGateGapTests
{
    private const string Build = "test-build";
    private const string Bluetooth = @"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&002C\8&1A2B3C&0&0A1B2C3D4E5F_C00000000";
    private const string Ch343 = @"USB\VID_1A86&PID_55D3\SYNTH_LOG_1";
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    // The owner's file could name a log bridge as a capture device by mistake. The command line must refuse it as the app does.
    [TestCase(Ch343, OpenDenialReason.LogOnlyEndpoint)]
    [TestCase(Bluetooth, OpenDenialReason.RoleMismatch)]
    public void TheCommandLineRefusesADeviceOfTheWrongKindWhateverTheGrantSays(string identity, OpenDenialReason expected)
    {
        IReadOnlyList<EndpointSnapshot> endpoints = PresentEndpointMapper.Map([new PresentPortDevice("COM9", identity, 1, null, null)]);

        OpenDecision decision = OpenAuthorizer.Evaluate(
            Policy(OpenScope.SyntheticUsb, DeviceRole.UsbCaptureBridge, identity), OpenScope.SyntheticUsb, Build, Now, "COM9", endpoints, TimeSpan.Zero);

        Assert.That(decision.Reason, Is.EqualTo(expected));
    }

    [Test]
    public void ABluetoothPortIsNeverOpenedAsOurOwnReader()
    {
        var inventory = new Inventory(new PnpPortInventoryEntry("COM9", Bluetooth, 1));
        ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 1);

        ClosedPolicyResolutionResult result = ClosedPolicyEndpointSelector.RevalidateAndAuthorize(
            Policy(OpenScope.G3CarRead, DeviceRole.UsbCaptureBridge, Bluetooth), OpenScope.G3CarRead, Build, Now,
            selected.Descriptor!, inventory, TimeSpan.Zero, 2);

        Assert.That(result.Reason, Is.EqualTo(OpenDenialReason.RoleMismatch));
    }

    [TestCase(@"USB\VID_10C4&PID_EA70\SYNTH1", Description = "CP2105")]
    [TestCase(@"USB\VID_1A86&PID_55D4\SYNTH1", Description = "CH9102")]
    [TestCase(@"USB\VID_067B&PID_2303\SYNTH1", Description = "PL2303")]
    [TestCase(@"USB\VID_0403&PID_6015\SYNTH1", Description = "FT230X")]
    [TestCase(@"FTDIBUS\VID_0403+PID_6015+SYNTH1A\0000", Description = "FT230X as Windows names its port")]
    public void EveryCommonSerialChipIsALogBridgeForOurBoards(string instanceId) =>
        Assert.That(
            ClosedPolicyEndpointSelector.Select(new Inventory(new PnpPortInventoryEntry("COM9", instanceId, 1)), "COM9", 1).FailureReason,
            Is.EqualTo(OpenDenialReason.LogOnlyEndpoint));

    internal static OpenPolicy Policy(OpenScope scope, DeviceRole role, string identity) => OpenPolicy.Parse($$"""
        {"schema":"ovl.open-authorization.v1","grants":[{"scope":"{{scope}}","role":"{{role}}",
        "deviceIdentity":"{{identity.Replace(@"\", @"\\", StringComparison.Ordinal)}}","buildId":"{{Build}}",
        "reviewedBy":"test","issuedUtc":"2030-01-01T11:00:00Z","expiresUtc":"2030-01-01T13:00:00Z"}]}
        """);

    private sealed class Inventory(params PnpPortInventoryEntry[] entries) : IPnpPortInventoryProvider
    {
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => entries;
    }
}
