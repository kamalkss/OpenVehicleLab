#if OVL_CAR
using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Desktop.Car;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>What the Allow button writes, judged by the same strict reader that guards every open.</summary>
[TestFixture]
public sealed class PermissionWriterTests
{
    private const string Build = "test-build";
    private const string Mine = @"BLE\0A1B2C3D4E5F";
    private const string Other = @"BLE\0A1B2C3D4E60";

    private string _directory = string.Empty;
    private string _path = string.Empty;
    private DateTimeOffset _now;

    [SetUp]
    public void CreateDirectory()
    {
        _directory = Directory.CreateTempSubdirectory("ovl-permission-").FullName;
        _path = Path.Combine(_directory, "OpenVehicleLab", OpenPolicyLocation.FileName);
        _now = new DateTimeOffset(2030, 6, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);
    }

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void AllowWritesOnlyTheTwoPurposesOfThisAdapterForFourHours()
    {
        Assert.That(Writer().Check(Request()).Reason, Is.EqualTo(OpenDenialReason.PolicyMissing));

        PermissionChange change = Writer().Allow(Request());

        OpenPolicy policy = OpenPolicy.Load(_path);
        Assert.Multiple(() =>
        {
            Assert.That(change.Succeeded, change.Message);
            Assert.That(policy.Grants.Select(static g => g.Scope), Is.EquivalentTo(Request().Scopes));
            Assert.That(policy.Grants, Has.All.Matches<OpenGrant>(g =>
                g.DeviceIdentity == Mine && g.BuildId == Build && g.Role == DeviceRole.BluetoothLeGatt
                && g.IssuedUtc == _now && g.ExpiresUtc == _now.AddHours(4)));
            Assert.That(Decide(policy, OpenScope.G3BleRead, Mine).IsAllowed);
            Assert.That(Decide(policy, OpenScope.G3BleRead, Other).Reason, Is.EqualTo(OpenDenialReason.IdentityMismatch));
            Assert.That(Decide(policy, OpenScope.G3BleRead, Mine, "other-build").Reason, Is.EqualTo(OpenDenialReason.BuildMismatch));
            Assert.That(Decide(policy, OpenScope.G3CarRead, Mine).Reason, Is.EqualTo(OpenDenialReason.ScopeNotGranted));
            Assert.That(Writer().Check(Request()).ExpiresUtc, Is.EqualTo(_now.AddHours(4)));
        });
    }

    [Test]
    public void ItEndsByItselfAndIsNeverRenewedByLooking()
    {
        Writer().Allow(Request());
        byte[] before = File.ReadAllBytes(_path);

        _now = _now.AddHours(4);
        PermissionStatus status = Writer().Check(Request());

        Assert.That(status.IsAllowed, Is.False);
        Assert.That(status.Reason, Is.EqualTo(OpenDenialReason.Expired));
        Assert.That(File.ReadAllBytes(_path), Is.EqualTo(before));
    }

    [Test]
    public void AllowAgainReplacesTheSameEntriesKeepsOtherValidOnesAndDropsExpiredOnes()
    {
        Writer().Allow(Request(Other, "older"));
        _now = _now.AddHours(3);
        Writer().Allow(Request(Other));
        Writer().Allow(Request());
        _now = _now.AddHours(2);

        Assert.That(Writer().Allow(Request()).Succeeded);

        OpenPolicy policy = OpenPolicy.Load(_path);
        Assert.Multiple(() =>
        {
            Assert.That(policy.Grants, Has.Count.EqualTo(4));
            Assert.That(policy.Grants, Has.None.Matches<OpenGrant>(static g => g.BuildId == "older"), "expired");
            Assert.That(Writer().Check(Request(Other)).ExpiresUtc, Is.EqualTo(_now.AddHours(2)), "kept as it was");
            Assert.That(Writer().Check(Request()).ExpiresUtc, Is.EqualTo(_now.AddHours(4)));
        });
    }

    [Test]
    public void RemoveTakesAwayOnlyThisAdapter()
    {
        Writer().Allow(Request());
        Writer().Allow(Request(Other));

        PermissionChange change = Writer().Remove(Request());

        Assert.That(change.Succeeded, change.Message);
        Assert.That(Writer().Check(Request()).IsAllowed, Is.False);
        Assert.That(Writer().Check(Request(Other)).IsAllowed);
    }

    [Test]
    public void RemovingWhatIsNotThereMakesNoFile()
    {
        Assert.That(Writer().Remove(Request()).Succeeded);
        Assert.That(File.Exists(_path), Is.False);
    }

    [Test]
    public void ADamagedFileIsKeptAsACopyAndThePersonIsTold()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, "{ damaged");

        PermissionChange change = Writer().Allow(Request());

        string copy = Directory.GetFiles(Path.GetDirectoryName(_path)!, "*damaged*").Single();
        Assert.Multiple(() =>
        {
            Assert.That(change.Succeeded);
            Assert.That(change.Message, Does.Contain("damaged").And.Contain(Path.GetFileName(copy)));
            Assert.That(File.ReadAllText(copy), Is.EqualTo("{ damaged"));
            Assert.That(Writer().Check(Request()).IsAllowed);
        });
    }

    [Test]
    public void AFileInsideGitIsNeverWritten()
    {
        Directory.CreateDirectory(Path.Combine(_directory, ".git"));

        PermissionChange change = Writer().Allow(Request());

        Assert.That(change.Succeeded, Is.False);
        Assert.That(change.Message, Does.Contain("Git"));
        Assert.That(Directory.Exists(Path.GetDirectoryName(_path)), Is.False);
    }

    [Test]
    public void AFailedWriteLeavesTheOldFileAndNoRest()
    {
        Writer().Allow(Request(Other));
        byte[] before = File.ReadAllBytes(_path);
        PermissionWriter interrupted = Writer();
        interrupted.BeforeReplace = static () => throw new IOException("power cut");

        PermissionChange change = interrupted.Allow(Request());

        Assert.Multiple(() =>
        {
            Assert.That(change.Succeeded, Is.False);
            Assert.That(change.Message, Does.Contain("not saved").And.Not.Contain(_directory));
            Assert.That(File.ReadAllBytes(_path), Is.EqualTo(before));
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(_path)!, "*.tmp*"), Is.Empty);
        });
    }

    [Test]
    public void AFileInUseIsNotOverwritten()
    {
        Writer().Allow(Request(Other));
        using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.That(Writer().Allow(Request()).Succeeded, Is.False);
        }

        Assert.That(Writer().Check(Request(Other)).IsAllowed);
        Assert.That(Writer().Check(Request()).IsAllowed, Is.False);
    }

    [Test]
    public async Task AFileHeldForAMomentIsReplacedWhenItIsFree()
    {
        Writer().Allow(Request(Other));
        var held = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);

        Task<PermissionChange> change = Task.Run(() => Writer().Allow(Request()));
        await Task.Delay(300);
        await held.DisposeAsync();

        Assert.That((await change).Succeeded);
        Assert.That(Writer().Check(Request()).IsAllowed);
    }

    [Test]
    public async Task TwoWindowsDoNotLoseEachOthersEntries()
    {
        string[] devices = [.. Enumerable.Range(0, 8).Select(static i => $@"BLE\0A1B2C3D4E{i:X2}")];

        await Task.WhenAll(devices.Select(d => Task.Run(() => Assert.That(Writer().Allow(Request(d)).Succeeded))));

        Assert.That(devices.Select(d => Writer().Check(Request(d)).IsAllowed), Has.All.True);
    }

    [Test]
    public void MoreEntriesThanTheReaderAcceptsAreRefusedAndTheFileStaysValid()
    {
        for (int i = 0; i < 16; i++)
        {
            Assert.That(Writer().Allow(Request($@"BLE\0A1B2C3D4E{i:X2}")).Succeeded);
        }

        Assert.That(Writer().Allow(Request(@"BLE\0A1B2C3D4EFF")).Succeeded, Is.False);
        Assert.That(OpenPolicy.Load(_path).IsLoaded);
    }

    private PermissionWriter Writer() => new(_path, () => _now);

    private static PermissionRequest Request(string identity = Mine, string build = Build) =>
        new("OBDII", DeviceRole.BluetoothLeGatt, identity, build, [OpenScope.G3BleAdapter, OpenScope.G3BleRead]);

    private OpenDecision Decide(OpenPolicy policy, OpenScope scope, string identity, string build = Build) => OpenAuthorizer.Evaluate(
        policy, scope, build, _now, "x", [new EndpointSnapshot("x", identity, "1", DeviceRole.BluetoothLeGatt)], TimeSpan.FromMinutes(30));
}
#endif
