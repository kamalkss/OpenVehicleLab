#if OVL_CAR
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Car;
using OpenVehicleLab.TestSupport;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>Only a person's click on Allow, after two ticks, makes a permission. Every file here is in a temporary folder.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class PermissionPanelTests
{
    private string _directory = string.Empty;
    private string _path = string.Empty;
    private DateTimeOffset _now;

    [SetUp]
    public void CreateDirectory()
    {
        _directory = Directory.CreateTempSubdirectory("ovl-panel-").FullName;
        _path = Path.Combine(_directory, OpenPolicyLocation.FileName);
        _now = new DateTimeOffset(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);
    }

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void WithoutTheClickThereIsNoFile() => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        panel.Show(null);
        Assert.That(panel.AllowButton.IsEnabled, Is.False);
        panel.Show(Request());
        panel.ShowRefusal(OpenDenialReason.PolicyMissing);
        panel.Refresh();
        Assert.That(panel.AllowButton.IsEnabled, Is.False);
        panel.Mine.IsChecked = true;
        Assert.That(panel.AllowButton.IsEnabled, Is.False);
        panel.Safe.IsChecked = true;

        Assert.Multiple(() =>
        {
            Assert.That(panel.AllowButton.IsEnabled);
            Assert.That(panel.AllowButton.IsDefault, Is.False);
            Assert.That(KeyboardNavigation.GetAcceptsReturn(panel.AllowButton), Is.False, "Enter must not press it, even with the focus on it");
            Assert.That(Directory.GetFiles(_directory), Is.Empty);
        });
        return Task.CompletedTask;
    });

    [Test]
    public void OneClickAllowsItAndTheScreenSaysWhatAndUntilWhen() => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        panel.Car = "Test car";
        panel.Show(Request());
        Assert.That(panel.StatusText, Does.Contain("OBDII").And.Contain("Test car").And.Contain("4 hours").And.Not.Contain("0A1B2C"));

        Allow(panel);

        string end = _now.AddHours(4).ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Multiple(() =>
        {
            Assert.That(panel.StatusText, Does.Contain($"Allowed until {end}"));
            Assert.That(panel.IsAsking, Is.False);
            Assert.That(panel.RemoveButton.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(panel.DetailsText, Does.Contain("G3BleRead").And.Contain(@"BLE\0A1B2C3D4E5F").And.Contain("test-build"));
            Assert.That(OpenPolicy.Load(_path).Grants, Has.Count.EqualTo(2));
        });
        return Task.CompletedTask;
    });

    [Test]
    public void AfterAnUpdateItAsksAgainAndSaysWhy() => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        panel.Show(Request());
        Allow(panel);

        panel.Show(Request() with { BuildId = "newer-build" });

        Assert.That(panel.StatusText, Does.Contain("The app was updated"));
        Assert.That(panel.IsAsking);
        return Task.CompletedTask;
    });

    [Test]
    public void TicksCountForOneDeviceOnly() => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        panel.Show(Request());
        panel.Mine.IsChecked = panel.Safe.IsChecked = true;
        panel.Show(Request());
        Assert.That(panel.AllowButton.IsEnabled, "the same device again keeps them");

        panel.Show(Request(@"BLE\0A1B2C3D4E60"));

        Assert.That(panel.Mine.IsChecked, Is.False);
        Assert.That(panel.AllowButton.IsEnabled, Is.False);
        return Task.CompletedTask;
    });

    [Test]
    public void AnotherCarNeedsNewTicks() => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        panel.Car = "One";
        panel.Show(Request());
        panel.Mine.IsChecked = panel.Safe.IsChecked = true;

        panel.Car = "Two";

        Assert.That(panel.AllowButton.IsEnabled, Is.False);
        Assert.That(panel.StatusText, Does.Contain("Two"));
        return Task.CompletedTask;
    });

    [Test]
    public void ItAsksAgainWhenThePermissionEndsOrIsTooShortForOneReading() => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        panel.Show(Request());
        Allow(panel);

        _now = _now.AddHours(4).AddMinutes(-20);
        panel.Refresh();
        Assert.That(panel.IsAsking, "20 minutes do not cover a 30-minute connection");
        Assert.That(panel.AllowButton.IsEnabled, Is.False, "old ticks do not count");
        Assert.That(panel.StatusText, Does.Contain("Allowed until"));

        _now = _now.AddMinutes(20);
        panel.Refresh();
        Assert.That(panel.StatusText, Does.Contain("ended"));
        Assert.That(panel.RemoveButton.Visibility, Is.Not.EqualTo(Visibility.Visible));
        return Task.CompletedTask;
    });

    [Test]
    public void RemoveTakesThePermissionAwayAtOnce() => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        panel.Show(Request());
        Allow(panel);

        Click(panel.RemoveButton);

        Assert.That(OpenPolicy.Load(_path).Grants, Is.Empty);
        Assert.That(panel.IsAsking);
        return Task.CompletedTask;
    });

    [TestCase(OpenDenialReason.Expired, DeviceRole.BluetoothLeGatt, "Allow again")]
    [TestCase(OpenDenialReason.BuildMismatch, DeviceRole.UsbCaptureBridge, "Allow again")]
    [TestCase(OpenDenialReason.IdentityMismatch, DeviceRole.BluetoothLeGatt, "Allow again")]
    [TestCase(OpenDenialReason.ArrivalChanged, DeviceRole.UsbObdAdapter, "Search again")]
    [TestCase(OpenDenialReason.EndpointNotFound, DeviceRole.BluetoothLeGatt, "Search again")]
    [TestCase(OpenDenialReason.EndpointListUnavailable, DeviceRole.UsbObdAdapter, "Search again")]
    [TestCase(OpenDenialReason.EndpointListUnavailable, DeviceRole.BluetoothLeGatt, "Open Bluetooth settings")]
    [TestCase(OpenDenialReason.NotPaired, DeviceRole.BluetoothSerial, "Open Bluetooth settings")]
    public void ARefusalOffersTheButtonThatHelps(OpenDenialReason reason, DeviceRole role, string expected) => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        int searches = 0, settings = 0;
        panel.SearchAgain = () => searches++;
        panel.OpenBluetoothSettings = () => settings++;
        panel.Show(Request() with { Role = role });

        panel.ShowRefusal(reason);
        Button help = expected == "Allow again" ? panel.AllowButton : panel.FixButton;
        Assert.That(help.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(help.Content, Is.EqualTo(expected));
        Click(help);

        Assert.Multiple(() =>
        {
            Assert.That(searches, Is.EqualTo(expected == "Search again" ? 1 : 0));
            Assert.That(settings, Is.EqualTo(expected == "Open Bluetooth settings" ? 1 : 0));
            Assert.That(Directory.GetFiles(_directory), Is.Empty, "without the ticks nothing is allowed");
        });
        return Task.CompletedTask;
    });

    [Test]
    public void ADeviceThatCannotBeUsedGetsAdviceButNoButton() => RunStaWpfTest(() =>
    {
        PermissionPanel panel = Panel();
        panel.Show(Request());

        panel.ShowRefusal(OpenDenialReason.IdentityUnavailable);

        Assert.That(panel.AdviceText, Is.Not.Empty);
        Assert.That(panel.FixButton.Visibility, Is.EqualTo(Visibility.Collapsed));
        panel.ClearRefusal();
        Assert.That(panel.AdviceText, Is.Empty);
        return Task.CompletedTask;
    });

    [Test]
    public void EveryReasonHasAnAnswer() => Assert.That(
        Enum.GetValues<OpenDenialReason>().Select(static r => RefusalAdvice.Text(RefusalAdvice.For(r, true, true))), Has.All.Not.Empty);

    /// <summary>The real opening code, with the pretend car behind it, is the judge.</summary>
    [Test]
    public void TheRealGateOpensAfterAllowAndStaysClosedAfterRemove() => RunStaWpfTest(async () =>
    {
        using var bench = new PretendCarBench();
        var panel = new PermissionPanel(new PermissionWriter(bench.PolicyPath, () => bench.Now));
        panel.Show(new PermissionRequest(
            "Board", DeviceRole.UsbCaptureBridge, bench.Endpoint.DeviceInstanceId!, PretendCarBench.BuildId, [OpenScope.BenchPretendCar]));
        CarReaderTransport Open(CarReaderTarget target) => CarReaderTransport.Open(bench.Config, target, bench.Endpoint, TimeSpan.FromMinutes(30));
        Assert.That(Assert.Throws<OpenRefusedException>(() => Open(CarReaderTarget.BenchPretendCar))!.Reason, Is.EqualTo(OpenDenialReason.PolicyMissing));

        Allow(panel);

        await using (Open(CarReaderTarget.BenchPretendCar))
        {
            Assert.That(bench.OpenCount, Is.EqualTo(1));
        }

        Assert.That(
            Assert.Throws<OpenRefusedException>(() => Open(CarReaderTarget.Car))!.Reason,
            Is.EqualTo(OpenDenialReason.ScopeNotGranted),
            "the desk is not the car");
        Click(panel.RemoveButton);
        Assert.Throws<OpenRefusedException>(() => Open(CarReaderTarget.BenchPretendCar));
        Assert.That(bench.OpenCount, Is.EqualTo(1));
    });

    internal static void Allow(PermissionPanel panel)
    {
        panel.Mine.IsChecked = panel.Safe.IsChecked = true;
        Assert.That(panel.AllowButton.IsEnabled);
        Click(panel.AllowButton);
    }

    internal static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private PermissionPanel Panel() => new(new PermissionWriter(_path, () => _now));

    private static PermissionRequest Request(string identity = @"BLE\0A1B2C3D4E5F") =>
        new("OBDII", DeviceRole.BluetoothLeGatt, identity, "test-build", [OpenScope.G3BleAdapter, OpenScope.G3BleRead]);
}
#endif
