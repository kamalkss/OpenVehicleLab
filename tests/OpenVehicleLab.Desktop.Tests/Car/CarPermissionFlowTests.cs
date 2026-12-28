#if OVL_CAR
using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Desktop.Car;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>The permission panel on the real car screens. The ports are invented and the file is in a temporary folder.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CarPermissionFlowTests
{
    private const string Board = @"USB\VID_303A&PID_1001\SYNTH_BOARD";
    private const string Adapter = @"USB\VID_0403&PID_6001\SYNTHFT1";

    private string _directory = string.Empty;
    private string _path = string.Empty;

    [SetUp]
    public void CreateDirectory()
    {
        _directory = Directory.CreateTempSubdirectory("ovl-car-permission-").FullName;
        _path = Path.Combine(_directory, OpenPolicyLocation.FileName);
    }

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [TestCase(0, OpenScope.BenchPretendCar)]
    [TestCase(1, OpenScope.G3CarRead)]
    [TestCase(2, OpenScope.G2CarListen)]
    public void ABoardIsAllowedForTheChosenPurposeOnly(int target, OpenScope scope) => RunStaWpfTest(() =>
    {
        using CarLiveView view = View();
        view.TargetIndex = target;
        PermissionRequest request = view.Permission.Request!;
        Assert.That(request.DeviceIdentity, Is.EqualTo(Board));

        PermissionPanelTests.Allow(view.Permission);

        OpenGrant grant = OpenPolicy.Load(_path).Grants.Single();
        Assert.That(grant.Scope, Is.EqualTo(scope));
        view.TargetIndex = target == 0 ? 1 : 0;
        Assert.That(view.Permission.IsAsking, "another purpose needs its own permission");
        return Task.CompletedTask;
    });

    [Test]
    public void LookingAtEveryScreenWritesNothing() => RunStaWpfTest(() =>
    {
        using CarLiveView view = View();
        for (int target = 0; target < 6; target++)
        {
            view.TargetIndex = target;
            Assert.That(view.Permission.AllowButton.IsEnabled, Is.False);
        }

        Assert.That(Directory.GetFiles(_directory), Is.Empty);
        return Task.CompletedTask;
    });

    [Test]
    public void AnAdapterMustBeChosenFirstAndARefusedCheckOffersAllow() => RunStaWpfTest(async () =>
    {
        using CarLiveView view = View();
        view.TargetIndex = 4;
        Assert.That(view.Permission.Request, Is.Null);
        var adapters = (UsbObdAdapterView)view.HostedContent!;

        adapters.SelectedIndex = 0;
        await adapters.CheckAsync();

        Assert.Multiple(() =>
        {
            Assert.That(view.Permission.Request!.DeviceIdentity, Is.EqualTo(Adapter));
            Assert.That(view.Permission.AllowButton.Content, Is.EqualTo("Allow again"));
            Assert.That(view.Permission.IsEnabled);
        });
    });

    [Test]
    public void ARefusedReadingOffersAllowAndSearchAgainGoesBackToTheList() => RunStaWpfTest(async () =>
    {
        var ports = new List<PnpPortInventoryEntry>(Ports);
        using CarLiveView view = View(ports);
        view.TargetIndex = 4;
        ((UsbObdAdapterView)view.HostedContent!).SelectedIndex = 0;
        view.ReadThroughUsbAdapter("COM5");
        var monitor = (AcquisitionMonitor)view.HostedContent!;

        await monitor.ConnectSimulatorAsync();
        await Settle(view);
        Assert.That(view.Permission.AllowButton.Content, Is.EqualTo("Allow again"));
        PermissionPanelTests.Allow(view.Permission);
        Assert.That(view.Permission.AdviceText, Is.Empty);

        ports.Clear();
        await monitor.ConnectSimulatorAsync();
        await Settle(view);
        Assert.That(view.Permission.FixButton.Content, Is.EqualTo("Search again"));
        PermissionPanelTests.Click(view.Permission.FixButton);

        Assert.That(view.HostedContent, Is.InstanceOf<UsbObdAdapterView>());
    });

    [Test]
    public void ARefusedListenOffersAllow() => RunStaWpfTest(async () =>
    {
        using CarLiveView view = View();
        view.TargetIndex = 2;

        await ((CarListenView)view.HostedContent!).ListenAsync();

        Assert.That(view.Permission.AllowButton.Content, Is.EqualTo("Allow again"));
        Assert.That(view.Permission.IsEnabled);
    });

    private static readonly PnpPortInventoryEntry[] Ports =
    [
        new("COM9", Board, 1000, HardwareDescription: "USB JTAG/serial debug unit"),
        new("COM5", Adapter, 1),
    ];

    private static async Task Settle(CarLiveView view) =>
        await view.Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.Background);

    private CarLiveView View(IReadOnlyList<PnpPortInventoryEntry>? ports = null) =>
        new(static _ => { }, static _ => { }, static (_, _) => { }, new FixedPorts(ports ?? Ports), _path);

    private sealed class FixedPorts(IReadOnlyList<PnpPortInventoryEntry> ports) : IPnpPortInventoryProvider
    {
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => [.. ports];
    }
}
#endif
