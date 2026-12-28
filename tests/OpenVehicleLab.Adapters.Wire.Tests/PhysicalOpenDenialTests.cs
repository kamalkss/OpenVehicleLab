using NUnit.Framework;
using OpenVehicleLab.Cli;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// SB05: a call counter on a fake transport factory proves denied requests construct and open nothing.
/// No System.IO.Ports type is used here; nothing is enumerated or opened.
/// </summary>
[TestFixture]
public sealed class PhysicalOpenDenialTests
{
    private const string Build = "synthetic-build";
    private const string Device = "synthetic-device-1";
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        Assume.That(OperatingSystem.IsWindows(), "Both commands are Windows-only.");
        _dir = Path.Combine(Path.GetTempPath(), "ovl-sb05-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (_dir is not null && Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string PolicyPath => Path.Combine(_dir, OpenPolicyLocation.FileName);

    private string Workspace => Path.Combine(_dir, "ws");

    private void WritePolicy(string scope, string role = "UsbCaptureBridge", string device = Device, int startHours = -1, int endHours = 1) =>
        File.WriteAllText(PolicyPath,
            "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[{" +
            $"\"scope\":\"{scope}\",\"role\":\"{role}\",\"deviceIdentity\":\"{device}\",\"buildId\":\"{Build}\",\"reviewedBy\":\"synthetic-reviewer\"," +
            $"\"issuedUtc\":\"{Now.AddHours(startHours):yyyy-MM-ddTHH:mm:ss}Z\",\"expiresUtc\":\"{Now.AddHours(endHours):yyyy-MM-ddTHH:mm:ss}Z\"}}]}}");

    private void WritePolicyEndingIn(string scope, TimeSpan remaining) =>
        File.WriteAllText(PolicyPath,
            "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[{" +
            $"\"scope\":\"{scope}\",\"role\":\"UsbCaptureBridge\",\"deviceIdentity\":\"{Device}\",\"buildId\":\"{Build}\",\"reviewedBy\":\"synthetic-reviewer\"," +
            $"\"issuedUtc\":\"{Now.AddHours(-1):yyyy-MM-ddTHH:mm:ss}Z\",\"expiresUtc\":\"{Now.Add(remaining):yyyy-MM-ddTHH:mm:ss}Z\"}}]}}");

    private PhysicalOpenServices Services(FakeFactory factory, params EndpointSnapshot[] endpoints) =>
        new(PolicyPath, new FakeCatalog(endpoints), factory, () => Now, Build);

    private static EndpointSnapshot[] One() => [new("COM9", Device, "a1")];

    private async Task<(int Exit, string Err)> RunUsb(PhysicalOpenServices services)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await AcquireCommand.RunAsync(["--port", "COM9", "--workspace", Workspace, "--session", "sb05-usb"], output, error, services);
        return (exit, error.ToString());
    }

    private async Task<(int Exit, string Err)> RunCan(PhysicalOpenServices services, int duration = 1)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await AcquireCanCommand.RunAsync(["--port", "COM9", "--workspace", Workspace, "--session", "sb05-can", "--duration", duration.ToString(System.Globalization.CultureInfo.InvariantCulture)], output, error, services);
        return (exit, error.ToString());
    }

    private void AssertDeniedWithNothingConstructed(FakeFactory factory, (int Exit, string Err) result, OpenDenialReason reason)
    {
        Assert.That(result.Exit, Is.EqualTo(ExitCodes.InvalidUsage));
        Assert.That(result.Err, Does.Contain(reason.ToString()).And.Contain("No port was opened"));
        Assert.That(factory.CreateCount, Is.Zero, "no adapter may be constructed");
        Assert.That(factory.OpenCount, Is.Zero);
        Assert.That(Directory.Exists(Workspace), Is.False, "a denied request must not touch the workspace");
    }

    [Test]
    public async Task MissingPolicyDeniesBothCommands()
    {
        var factory = new FakeFactory();
        AssertDeniedWithNothingConstructed(factory, await RunUsb(Services(factory, One())), OpenDenialReason.PolicyMissing);
        AssertDeniedWithNothingConstructed(factory, await RunCan(Services(factory, One())), OpenDenialReason.PolicyMissing);
    }

    [Test]
    public async Task ExpiredPolicyDeniesBothCommands()
    {
        WritePolicy("SyntheticUsb", startHours: -3, endHours: -2);
        var factory = new FakeFactory();
        AssertDeniedWithNothingConstructed(factory, await RunUsb(Services(factory, One())), OpenDenialReason.Expired);
        WritePolicy("G1CanListenOnly", startHours: -3, endHours: -2);
        AssertDeniedWithNothingConstructed(factory, await RunCan(Services(factory, One())), OpenDenialReason.Expired);
    }

    [Test]
    public async Task MismatchedIdentityDenies()
    {
        WritePolicy("SyntheticUsb", device: "another-device");
        var factory = new FakeFactory();
        AssertDeniedWithNothingConstructed(factory, await RunUsb(Services(factory, One())), OpenDenialReason.IdentityMismatch);
    }

    [Test]
    public async Task AmbiguousEndpointDenies()
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        AssertDeniedWithNothingConstructed(
            factory,
            await RunUsb(Services(factory, new EndpointSnapshot("COM9", Device, "a"), new EndpointSnapshot("COM9", "second", "b"))),
            OpenDenialReason.EndpointAmbiguous);
    }

    [Test]
    public async Task LogOnlyUartBridgeDenies()
    {
        WritePolicy("SyntheticUsb", role: "UartLogBridge");
        var factory = new FakeFactory();
        AssertDeniedWithNothingConstructed(factory, await RunUsb(Services(factory, One())), OpenDenialReason.LogOnlyEndpoint);
    }

    [Test]
    public async Task UsbGrantDoesNotCoverG1()
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        AssertDeniedWithNothingConstructed(factory, await RunCan(Services(factory, One())), OpenDenialReason.ScopeNotGranted);
    }

    [Test]
    public async Task ArrivalChangeBetweenAuthorizationAndOpenDeniesAndRequiresFreshSelection()
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        var catalog = new SequencedCatalog([new EndpointSnapshot("COM9", Device, "a1")], [new EndpointSnapshot("COM9", Device, "a2")]);
        var services = new PhysicalOpenServices(PolicyPath, catalog, factory, () => Now, Build);
        (int exit, string err) = await RunUsb(services);
        Assert.That(exit, Is.EqualTo(ExitCodes.InvalidUsage));
        Assert.That(err, Does.Contain(nameof(OpenDenialReason.ArrivalChanged)));
        Assert.That(factory.CreateCount, Is.Zero);
    }

    [Test]
    public void ReplayConstructsNoPhysicalAdapterAndTakesNoFactory()
    {
        // Replay has no PhysicalOpenServices parameter, so no factory can be reached from it.
        var factory = new FakeFactory();
        using var output = new StringWriter();
        using var error = new StringWriter();
        _ = ReplayCommand.Run(["--workspace", Workspace, "--session", "missing-01", "--digest"], output, error);
        Assert.That(factory.CreateCount, Is.Zero);
        Assert.That(typeof(ReplayCommand).GetMethod(nameof(ReplayCommand.Run))!.GetParameters().Select(p => p.ParameterType),
            Has.None.EqualTo(typeof(PhysicalOpenServices)));
    }

    [Test]
    public async Task ValidSimulatedPermissionOpensExactlyOneFakeAndReleasesItOnce()
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory { EndOfStream = true };
        (int exit, _) = await RunUsb(Services(factory, One()));
        Assert.That(exit, Is.Not.EqualTo(ExitCodes.Success), "an empty fake stream is not a capture");
        Assert.That(factory.CreateCount, Is.EqualTo(1));
        Assert.That(factory.OpenCount, Is.EqualTo(1));
        Assert.That(factory.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ValidG1PermissionOpensOnceAndCancellationReleasesOnce()
    {
        WritePolicy("G1CanListenOnly");
        var factory = new FakeFactory();
        _ = await RunCan(Services(factory, One()), duration: 1);
        Assert.That(factory.CreateCount, Is.EqualTo(1));
        Assert.That(factory.OpenCount, Is.EqualTo(1));
        Assert.That(factory.DisposeCount, Is.EqualTo(1));
    }

    // 5.3: the catalog or clock changes after step N (0 = first authorization, 1 = before create,
    // 2 = right before Open, 3 = right after Open).
    [TestCase(1, 0, 0, 0)]
    [TestCase(2, 1, 0, 1)]
    [TestCase(3, 1, 1, 1)]
    public async Task ArrivalChangeAtEachStepDeniesAndLeavesTheExpectedCounts(int changeAtCall, int creates, int opens, int disposes)
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        var catalog = new ScriptedCatalog(changeAtCall, [new EndpointSnapshot("COM9", Device, "a1")], [new EndpointSnapshot("COM9", Device, "a2")]);
        (int exit, string err) = await RunUsb(new PhysicalOpenServices(PolicyPath, catalog, factory, () => Now, Build));
        Assert.That(exit, Is.EqualTo(ExitCodes.InvalidUsage));
        Assert.That(err, Does.Contain(nameof(OpenDenialReason.ArrivalChanged)));
        Assert.That(factory.CreateCount, Is.EqualTo(creates));
        Assert.That(factory.OpenCount, Is.EqualTo(opens));
        Assert.That(factory.DisposeCount, Is.EqualTo(disposes));
        Assert.That(factory.WriteCount, Is.Zero, "nothing may be written to a device that changed");
        Assert.That(catalog.Calls, Is.EqualTo(changeAtCall + 1), "no later check may run once a step denied");
    }

    [Test]
    public async Task ChangeRightAfterOpenSaysThePortWasOpenedAndClosedAndStillReleasesOnce()
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        var catalog = new ScriptedCatalog(3, [new EndpointSnapshot("COM9", Device, "a1")], [new EndpointSnapshot("COM9", Device, "a2")]);
        (_, string err) = await RunUsb(new PhysicalOpenServices(PolicyPath, catalog, factory, () => Now, Build));
        Assert.That(err, Does.Contain("was opened and closed again").And.Not.Contain("No port was opened"));
    }

    [TestCase("identity", 1)]
    [TestCase("identity", 2)]
    [TestCase("identity", 3)]
    [TestCase("moved", 2)]
    [TestCase("moved", 3)]
    [TestCase("second", 2)]
    [TestCase("second", 3)]
    public async Task OtherChangesAtEachStepDenyAndReleaseWhatWasCreated(string change, int changeAtCall)
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        EndpointSnapshot[] changed = change switch
        {
            "identity" => [new EndpointSnapshot("COM9", "another-device", "a1")],
            "moved" => [new EndpointSnapshot("COM10", Device, "a1")],
            _ => [new EndpointSnapshot("COM9", Device, "a1"), new EndpointSnapshot("COM9", "second-device", "b1")],
        };
        var catalog = new ScriptedCatalog(changeAtCall, [new EndpointSnapshot("COM9", Device, "a1")], changed);
        (int exit, _) = await RunUsb(new PhysicalOpenServices(PolicyPath, catalog, factory, () => Now, Build));
        Assert.That(exit, Is.EqualTo(ExitCodes.InvalidUsage));
        Assert.That(factory.DisposeCount, Is.EqualTo(factory.CreateCount), "everything constructed is released exactly once");
        Assert.That(factory.CreateCount, Is.EqualTo(changeAtCall == 1 ? 0 : 1));
        Assert.That(factory.OpenCount, Is.EqualTo(changeAtCall == 3 ? 1 : 0));
        Assert.That(factory.WriteCount, Is.Zero);
    }

    [TestCase(1, 0)]
    [TestCase(2, 1)]
    [TestCase(3, 1)]
    public async Task GrantExpiringBetweenStepsDeniesAsExpired(int expiresAtCall, int creates)
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        int calls = 0;
        DateTimeOffset Clock() => calls++ < expiresAtCall ? Now : Now.AddHours(2);
        (int exit, string err) = await RunUsb(new PhysicalOpenServices(PolicyPath, new FakeCatalog(One()), factory, Clock, Build));
        Assert.That(exit, Is.EqualTo(ExitCodes.InvalidUsage));
        Assert.That(err, Does.Contain(nameof(OpenDenialReason.Expired)));
        Assert.That(factory.CreateCount, Is.EqualTo(creates));
        Assert.That(factory.DisposeCount, Is.EqualTo(creates));
        Assert.That(factory.WriteCount, Is.Zero);
    }

    // 5.5: the run must fit in the grant (decision: deny, never shorten).
    [Test]
    public async Task CanRunLongerThanTheGrantDeniesBeforeAnythingIsConstructed()
    {
        WritePolicyEndingIn("G1CanListenOnly", TimeSpan.FromSeconds(30));
        var factory = new FakeFactory();
        // 60 s capture plus the 6 s grace stop is the longest this command can stay open.
        AssertDeniedWithNothingConstructed(factory, await RunCan(Services(factory, One()), duration: 60), OpenDenialReason.DurationExceedsGrant);
    }

    [Test]
    public async Task CanRunExactlyFittingTheGrantIsAllowedAndOneSecondMoreIsDenied()
    {
        WritePolicyEndingIn("G1CanListenOnly", TimeSpan.FromSeconds(7));
        var denied = new FakeFactory();
        AssertDeniedWithNothingConstructed(denied, await RunCan(Services(denied, One()), duration: 2), OpenDenialReason.DurationExceedsGrant);
        var allowed = new FakeFactory();
        _ = await RunCan(Services(allowed, One()), duration: 1);
        Assert.That(allowed.CreateCount, Is.EqualTo(1));
    }

    [Test]
    public async Task UsbRunNeedsTheWholeThirtySecondDeadlineInsideTheGrant()
    {
        WritePolicyEndingIn("SyntheticUsb", TimeSpan.FromSeconds(29));
        var denied = new FakeFactory();
        AssertDeniedWithNothingConstructed(denied, await RunUsb(Services(denied, One())), OpenDenialReason.DurationExceedsGrant);
        WritePolicyEndingIn("SyntheticUsb", TimeSpan.FromSeconds(31));
        var allowed = new FakeFactory { EndOfStream = true };
        _ = await RunUsb(Services(allowed, One()));
        Assert.That(allowed.CreateCount, Is.EqualTo(1));
    }

    // 5.2 at command level: no arrival time means no open.
    [Test]
    public async Task EndpointWithoutAnArrivalStampDeniesBothCommands()
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        AssertDeniedWithNothingConstructed(factory, await RunUsb(Services(factory, new EndpointSnapshot("COM9", Device, string.Empty))), OpenDenialReason.ArrivalUnavailable);
        WritePolicy("G1CanListenOnly");
        AssertDeniedWithNothingConstructed(factory, await RunCan(Services(factory, new EndpointSnapshot("COM9", Device, string.Empty))), OpenDenialReason.ArrivalUnavailable);
    }

    // Added with the catalog change: a device list that cannot be read must deny, not crash or guess.
    [Test]
    public async Task UnreadableDeviceListDeniesAndConstructsNothing()
    {
        WritePolicy("SyntheticUsb");
        var factory = new FakeFactory();
        var services = new PhysicalOpenServices(PolicyPath, new ThrowingCatalog(), factory, () => Now, Build);
        AssertDeniedWithNothingConstructed(factory, await RunUsb(services), OpenDenialReason.EndpointListUnavailable);
    }

    // 5.4 at command level.
    [Test]
    public async Task ConflictingCaptureAndLogOnlyGrantsDenyAndConstructNothing()
    {
        string grant(string role) =>
            $"{{\"scope\":\"SyntheticUsb\",\"role\":\"{role}\",\"deviceIdentity\":\"{Device}\",\"buildId\":\"{Build}\",\"reviewedBy\":\"synthetic-reviewer\"," +
            $"\"issuedUtc\":\"{Now.AddHours(-1):yyyy-MM-ddTHH:mm:ss}Z\",\"expiresUtc\":\"{Now.AddHours(1):yyyy-MM-ddTHH:mm:ss}Z\"}}";
        File.WriteAllText(PolicyPath, "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[" + grant("UsbCaptureBridge") + "," + grant("UartLogBridge") + "]}");
        var factory = new FakeFactory();
        AssertDeniedWithNothingConstructed(factory, await RunUsb(Services(factory, One())), OpenDenialReason.PolicyInvalid);
    }

    private sealed class FakeCatalog(EndpointSnapshot[] endpoints) : IEndpointCatalog
    {
        public IReadOnlyList<EndpointSnapshot> Snapshot() => endpoints;
    }

    /// <summary>Returns the first list on the first call, then the second list.</summary>
    private sealed class SequencedCatalog(EndpointSnapshot[] first, EndpointSnapshot[] later) : IEndpointCatalog
    {
        private int _calls;

        public IReadOnlyList<EndpointSnapshot> Snapshot() => _calls++ == 0 ? first : later;
    }

    private sealed class ThrowingCatalog : IEndpointCatalog
    {
        public IReadOnlyList<EndpointSnapshot> Snapshot() => throw new System.ComponentModel.Win32Exception(5, "synthetic failure");
    }

    /// <summary>Returns <c>before</c> for calls 0 to changeAtCall-1 and <c>after</c> from call changeAtCall on, and counts calls.</summary>
    private sealed class ScriptedCatalog(int changeAtCall, EndpointSnapshot[] before, EndpointSnapshot[] after) : IEndpointCatalog
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public IReadOnlyList<EndpointSnapshot> Snapshot() => Interlocked.Increment(ref _calls) - 1 < changeAtCall ? before : after;
    }

    private sealed class FakeFactory : ITransportFactory
    {
        private int _writes;

        public int WriteCount => Volatile.Read(ref _writes);

        private int _create;
        private int _open;
        private int _dispose;

        public bool EndOfStream { get; init; }

        public int CreateCount => Volatile.Read(ref _create);

        public int OpenCount => Volatile.Read(ref _open);

        public int DisposeCount => Volatile.Read(ref _dispose);

        public IOpenableTransport Create(string portName, int readBufferSize, int writeBufferSize)
        {
            Interlocked.Increment(ref _create);
            return new FakeTransport(this);
        }

        private sealed class FakeTransport(FakeFactory owner) : IOpenableTransport
        {
            private readonly SilentStream _stream = new(owner.EndOfStream, () => Interlocked.Increment(ref owner._writes));

            public Stream BaseStream => _stream;

            public int BytesToRead => 0;

            public void Open() => Interlocked.Increment(ref owner._open);

            public void Dispose()
            {
                Interlocked.Increment(ref owner._dispose);
                _stream.Release();
            }
        }
    }

    /// <summary>Accepts writes, never produces bytes; blocks reads until cancelled or released, unless it is at end of stream.</summary>
    private sealed class SilentStream(bool endOfStream, Action onWrite) : Stream
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _released.TrySetResult();

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!endOfStream)
            {
                _released.Task.Wait();
            }

            return 0;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!endOfStream)
            {
                await _released.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => onWrite();
    }
}
