#if OVL_CAR
using System.IO;
using System.Windows;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Car;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Lifecycle;

/// <summary>DEF-05: what the car view starts, it also stops. Nothing here connects or opens a port.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CarViewLifecycleTests
{
    private const int ListenOnly = 2;
    private const int Bluetooth = 3;
    private const int UsbObd = 4;
    private const int Ble = 5;
    private static readonly bool[] BothDisposed = [true, true];
    private static readonly bool[] FirstOnly = [true, false];

    [Test]
    public void SwitchingAwayFromTheAdapterDropsItsHandler() => RunStaWpfTest(() =>
    {
        using var view = NewView(out _);
        view.TargetIndex = Bluetooth;
        var adapters = (BluetoothAdapterView)view.HostedContent!;

        view.TargetIndex = 0;

        Assert.That(adapters.HasReadListener, Is.False);
        return Task.CompletedTask;
    });

    [Test]
    public void SwitchingAwayFromTheUsbAdapterDropsItsHandler() => RunStaWpfTest(() =>
    {
        using var view = NewView(out _);
        view.TargetIndex = UsbObd;
        var adapters = (UsbObdAdapterView)view.HostedContent!;
        Assert.That(adapters.HasReadListener, Is.True);

        view.TargetIndex = 0;

        Assert.That(adapters.HasReadListener, Is.False);
        return Task.CompletedTask;
    });

    [Test]
    public void TheManualViewKeepsThePcAwakeWhileConnectedAndLetsGoWhenItCloses() => RunStaWpfTest(() =>
    {
        CarLiveView view = NewView(out _);
        view.KeepPcAwake(true);
        view.KeepPcAwake(true);
        Assert.That(view.IsKeepingPcAwake);
        view.KeepPcAwake(false);
        Assert.That(view.IsKeepingPcAwake, Is.False);
        view.KeepPcAwake(true);

        view.Dispose();

        Assert.That(view.IsKeepingPcAwake, Is.False);
        return Task.CompletedTask;
    });

    [Test]
    public void ReadingThroughAUsbAdapterUsesACarProfileAndIsDisposedWithTheView() => RunStaWpfTest(() =>
    {
        CarLiveView view = NewView(out List<AcquisitionMonitor> monitors);
        view.TargetIndex = UsbObd;
        monitors.Clear();

        view.ReadThroughUsbAdapter("COM900");
        view.ReadThroughUsbAdapter("COM901");
        view.Dispose();

        Assert.That(monitors.Select(static m => m.IsDisposed), Is.EqualTo(BothDisposed));
        return Task.CompletedTask;
    });

    [Test]
    public void ChangingTheCarKeepsTheUsbAdapterList() => RunStaWpfTest(() =>
    {
        using var view = NewView(out _);
        view.TargetIndex = UsbObd;
        object? adapters = view.HostedContent;

        view.CarIndex = 1;

        Assert.That(view.HostedContent, Is.SameAs(adapters));
        return Task.CompletedTask;
    });

    [Test]
    public void TheUsbListOffersOnlyUsableAdaptersAndTheRightPermissionDetails() => RunStaWpfTest(() =>
    {
        const string identity = @"USB\VID_0403&PID_6001\SYNTHFT1";
        var ports = new FakePorts(
            new PnpPortInventoryEntry("COM5", @"FTDIBUS\VID_0403+PID_6001+SYNTHFT1A\0000", 1, identity, 1),
            new PnpPortInventoryEntry("COM6", @"USB\VID_1A86&PID_7523\5&1A2B3C&0&1", 1));
        var view = new UsbObdAdapterView(new UsbObdRoute(
            ports, () => ClosedPolicyHostConfig.CreateLockedDefault(inventory: ports, buildId: "test-build"), new Dictionary<string, int>()));

        view.SelectedIndex = 1;
        bool withoutSerial = view.CanUseSelection;
        view.SelectedIndex = 0;

        Assert.Multiple(() =>
        {
            Assert.That(view.Found, Has.Count.EqualTo(2));
            Assert.That(withoutSerial, Is.False);
            Assert.That(view.CanUseSelection, Is.True);
            Assert.That(view.Permission!.Details, Does.Contain("G3UsbObdAdapter").And.Contain("G3UsbObdRead")
                .And.Contain("role: UsbObdAdapter").And.Contain(identity).And.Contain("test-build"));
        });
        return Task.CompletedTask;
    });

    [Test]
    public void ACheckWithoutPermissionSaysSoAndRemembersNoSpeed() => RunStaWpfTest(async () =>
    {
        var ports = new FakePorts(new PnpPortInventoryEntry("COM5", @"USB\VID_0403&PID_6001\SYNTHFT1", 1));
        var speeds = new Dictionary<string, int> { ["COM5"] = 38400 };
        var view = new UsbObdAdapterView(new UsbObdRoute(
            ports, () => ClosedPolicyHostConfig.CreateLockedDefault(inventory: ports, buildId: "test-build"), speeds)) { SelectedIndex = 0 };

        await view.CheckAsync();

        Assert.That(view.ResultText, Does.Contain("Not opened (G3UsbObdAdapter)"));
        Assert.That(speeds, Is.Empty);
        Assert.That(view.CanUseSelection, Is.True);
    });

    [Test]
    public void SwitchingAwayFromTheBleAdapterDropsItsHandlerAndClosesIt() => RunStaWpfTest(() =>
    {
        using var view = NewView(out _);
        view.TargetIndex = Ble;
        var adapters = (BleAdapterView)view.HostedContent!;
        Assert.That(adapters.HasReadListener, Is.True);
        view.CarIndex = 1;
        Assert.That(view.HostedContent, Is.SameAs(adapters));

        view.TargetIndex = 0;

        Assert.That(adapters.HasReadListener, Is.False);
        Assert.That(adapters.IsDisposed, Is.True);
        return Task.CompletedTask;
    });

    [Test]
    public void TheCarOfAnyMakeIsReadOnlyThroughAnAdapterThatLooksForTheProtocol() => RunStaWpfTest(() =>
    {
        using CarLiveView view = NewView(out List<AcquisitionMonitor> monitors);
        view.CarIndex = CarProfile.All.Length;
        object? onTheBoard = view.HostedContent;
        view.MakeGroup = CarBrandFamily.MazdaFordEu;
        view.TargetIndex = Ble;
        monitors.Clear();

        view.ReadThroughAdapter("COM9");
        int overSerialBluetooth = monitors.Count;
        view.ReadThroughBleAdapter(new BleEndpoint(@"BLE\0A1B2C3D4E5F", "one", "1"));

        Assert.Multiple(() =>
        {
            Assert.That(onTheBoard, Is.Null, "our own reader has no profile for it");
            Assert.That(overSerialBluetooth, Is.Zero);
            Assert.That(monitors, Has.Count.EqualTo(1));
        });
        return Task.CompletedTask;
    });

    [Test]
    public void ReadingThroughABleAdapterIsDisposedWithTheView() => RunStaWpfTest(() =>
    {
        CarLiveView view = NewView(out List<AcquisitionMonitor> monitors);
        view.TargetIndex = Ble;
        monitors.Clear();

        view.ReadThroughBleAdapter(new BleEndpoint(@"BLE\0A1B2C3D4E5F", "one", "1"));
        view.ReadThroughBleAdapter(new BleEndpoint(@"BLE\0A1B2C3D4E60", "two", "1"));
        view.Dispose();

        Assert.That(monitors.Select(static m => m.IsDisposed), Is.EqualTo(BothDisposed));
        return Task.CompletedTask;
    });

    [Test]
    public void TheBleListOffersOnlyUsableDevicesAndTheRightPermissionDetails() => RunStaWpfTest(async () =>
    {
        var ble = new FakeBle();
        using var view = new BleAdapterView(new BleRoute(() => ble.Config(ClosedPolicyCompositionMode.ApprovedCarReader)));
        await view.DetectAsync();

        view.SelectedIndex = 1;
        bool unpaired = view.CanUseSelection;
        view.SelectedIndex = 0;

        Assert.Multiple(() =>
        {
            Assert.That(view.Found, Has.Count.EqualTo(2));
            Assert.That(unpaired, Is.False);
            Assert.That(view.CanUseSelection, Is.True);
            Assert.That(view.Found[0].Description + view.ResultText, Does.Not.Contain("0A1B2C"));
            Assert.That(view.Permission!.Details, Does.Contain("G3BleAdapter").And.Contain("G3BleRead")
                .And.Contain("role: BluetoothLeGatt").And.Contain(@"BLE\0A1B2C3D4E5F").And.Contain("test-build"));
            Assert.That(ble.Created, Is.Zero);
        });
    });

    [Test]
    public void TheAppFindsTheAdapterItselfAndChoosesTheOnlyLikelyOne() => RunStaWpfTest(async () =>
    {
        var ble = new FakeBle { Nearby = [Seen(0x0A1B2C3D4E70, "Neighbour TV"), Seen(0x0A1B2C3D4E71, "OBDII")] };
        using var view = new BleAdapterView(new BleRoute(() => ble.Config(ClosedPolicyCompositionMode.ApprovedCarReader)));
        await view.DetectAsync();
        Assert.Multiple(() =>
        {
            Assert.That(view.CanUseSelection, Is.True);
            Assert.That(view.ResultText, Does.Contain("OBDII").And.Contain("Check adapter").And.Not.Contain("Windows"));
            Assert.That(ble.Created, Is.Zero, "searching connects to nothing");
        });

        ble.Nearby = [Seen(0x0A1B2C3D4E71, "OBDII"), Seen(0x0A1B2C3D4E72, "Vlink")];
        await view.DetectAsync();
        Assert.That(view.CanUseSelection, Is.False, "with two likely adapters the person chooses");
    });

    private static BleSighting Seen(ulong address, string name) => new(address, IsRandomAddress: false, HasFixedAddress: true, name, [], -60);

    [Test]
    public void ABleCheckWithoutPermissionSaysSoAndConnectsToNothing() => RunStaWpfTest(async () =>
    {
        var ble = new FakeBle();
        using var view = new BleAdapterView(new BleRoute(() => ble.Config(ClosedPolicyCompositionMode.LockedClosed)));
        await view.DetectAsync();
        view.SelectedIndex = 0;

        await view.CheckAsync();

        Assert.That(view.ResultText, Does.Contain("Not opened (G3BleAdapter)"));
        Assert.That(ble.Created, Is.Zero);
        Assert.That(view.CanUseSelection, Is.True);
    });

    [Test]
    public void ClosingTheBleViewStopsWorkThatIsStillRunning() => RunStaWpfTest(async () =>
    {
        var ble = new FakeBle { Hangs = true };
        var view = new BleAdapterView(new BleRoute(() => ble.Config(ClosedPolicyCompositionMode.ApprovedCarReader)));
        Task listing = view.DetectAsync();
        await ble.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        view.Dispose();

        await listing.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(ble.Cancelled, Is.True);
    });

    [Test]
    public void ClosingStopsALinkThatIsStillConnecting() => RunStaWpfTest(async () =>
    {
        CarProfile car = CarProfile.All.First(static c => !c.IsBlocked);
        var started = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        var monitor = new AcquisitionMonitor(ElmConnectionProfile.CreateBleAdapter(car), transportFactory: null)
        {
            AsyncTransportFactory = async token =>
            {
                using CancellationTokenRegistration registration = token.Register(() => cancelled.TrySetResult());
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException("unreachable");
            },
        };

        Task connecting = monitor.ConnectSimulatorAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(connecting.IsCompleted, Is.False);
        monitor.Dispose();

        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await connecting.WaitAsync(TimeSpan.FromSeconds(10));
    });

    [Test]
    public void ReadingThroughTheAdapterAgainDisposesTheMonitorItReplaces() => RunStaWpfTest(() =>
    {
        using var view = NewView(out List<AcquisitionMonitor> monitors);
        view.TargetIndex = Bluetooth;
        monitors.Clear();

        view.ReadThroughAdapter("COM900");
        view.ReadThroughAdapter("COM901");

        Assert.That(monitors.Select(static m => m.IsDisposed), Is.EqualTo(FirstOnly));
        return Task.CompletedTask;
    });

    [Test]
    public void DisposingTheViewStopsItsTimerAndDisposesItsMonitor() => RunStaWpfTest(() =>
    {
        CarLiveView view = NewView(out List<AcquisitionMonitor> monitors);
        view.Limit.Start();

        view.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(view.Limit.IsEnabled, Is.False);
            Assert.That(monitors[^1].IsDisposed, Is.True);
            Assert.That(view.HostedContent, Is.Null);
        });
        return Task.CompletedTask;
    });

    [Test]
    public void DisposingTheViewDisposesItsListener() => RunStaWpfTest(() =>
    {
        CarLiveView view = NewView(out _);
        view.TargetIndex = ListenOnly;
        var listener = (CarListenView)view.HostedContent!;

        view.Dispose();

        Assert.That(listener.IsDisposed, Is.True);
        return Task.CompletedTask;
    });

    [Test]
    public void SwitchingTabsKeepsTheMonitor() => RunStaWpfTest(async () =>
    {
        using CarLiveView view = NewView(out List<AcquisitionMonitor> monitors);
        var window = new Window { Content = view, ShowInTaskbar = false, Left = -10000, Width = 900, Height = 600 };
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.Background);

        window.Content = null; // What a tab switch does: unload, not shutdown.
        await Dispatcher.Yield(DispatcherPriority.Background);

        Assert.That(monitors[^1].IsDisposed, Is.False);
        window.Close();
    });

    [Test]
    public void TheMainWindowStopsTheCarViewBeforeItClosesAndThenDisposesIt() => RunStaWpfTest(async () =>
    {
        string folder = Directory.CreateTempSubdirectory("ovl-carview-").FullName;
        try
        {
            var window = new MainWindow(
                initialWorkspace: null,
                initialSessionId: null,
                loadDemoOnStartup: false,
                loadEnhancedDemoOnStartup: false,
                historyStore: new LocalVehicleHistoryStore(Path.Combine(folder, "history.json")),
                noteStore: new LocalResearchNoteStore(Path.Combine(folder, "notes.json")),
                guidedStore: new LocalGuidedInvestigationStore(Path.Combine(folder, "guided.json")))
            {
                ShowInTaskbar = false,
                Left = -10000,
            };
            CarHomeView view = window.CarView!;
            Assert.That(window.CarViewShutdown is not null, Is.True);
            var stopping = new TaskCompletionSource();
            window.CarViewShutdown = () => stopping.Task;
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();

            window.Close();
            Assert.That(closed.Task.IsCompleted, Is.False, "The window must wait for the car view to stop.");

            stopping.SetResult();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
            Assert.That(view.Wizard, Is.Null);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    private sealed class FakePorts(params PnpPortInventoryEntry[] entries) : IPnpPortInventoryProvider
    {
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => entries;
    }

    private sealed class FakeBle : IBleAdapterInventoryProvider, IBleGattLinkFactory, IBleScanner
    {
        public int Created { get; private set; }
        public bool Hangs { get; init; }
        public TaskCompletionSource Started { get; } = new();
        public bool Cancelled { get; private set; }

        public BleHostConfig Config(ClosedPolicyCompositionMode mode) => new(
            mode, "no-such-policy.json", this, this, new InProcessEndpointLeaseRegistry(), static () => DateTimeOffset.UtcNow, "test-build", "test")
        {
            Scanner = this,
        };

        /// <summary>When set, these are in the air and nothing is paired.</summary>
        public BleSighting[]? Nearby { get; set; }

        public Task<IReadOnlyList<BleSighting>> SearchAsync(TimeSpan duration, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BleSighting>>(Nearby ?? []);

        public async Task<IReadOnlyList<BleInventoryEntry>> ReadPairedAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Hangs ? Timeout.Infinite : 0, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }

            return Nearby is not null ? [] :
            [
                new("two", 0x0A1B2C3D4E60, "Another device", IsPaired: false, "1"),
                new("one", 0x0A1B2C3D4E5F, "Pretend OBD", IsPaired: true, "1"),
            ];
        }

        public IBleGattLink Create(BleEndpoint endpoint)
        {
            Created++;
            throw new InvalidOperationException("Nothing may be connected here.");
        }
    }

    private static CarLiveView NewView(out List<AcquisitionMonitor> monitors)
    {
        var created = new List<AcquisitionMonitor>();
        monitors = created;
        return new CarLiveView(created.Add, static _ => { }, static (_, _) => { }, new FakePorts(), "no-such-policy.json");
    }
}
#endif
