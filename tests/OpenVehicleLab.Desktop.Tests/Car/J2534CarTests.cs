#if OVL_CAR
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Car;
using OpenVehicleLab.Desktop.Tests.Workbench;
using static OpenVehicleLab.Desktop.Car.Win32J2534NativeLibrary;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>
/// J2534-OBD-01 on Windows. No J2534 DLL is loaded and the registry is not read: the "driver" is managed code behind
/// real function pointers, and the installed list is made up.
/// </summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class J2534CarTests
{
    private static readonly string[] Fields = ["ProtocolId", "RxStatus", "TxFlags", "Timestamp", "DataSize", "ExtraDataIndex", "Data"];

    // ---- the native layout ----

    [Test]
    public void TheMessageLayoutIsTheOneOfJ2534Version404()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Marshal.SizeOf<PassThruMessage>(), Is.EqualTo(24 + 4128));
            Assert.That(
                string.Join(' ', Fields.Select(static field => (int)Marshal.OffsetOf<PassThruMessage>(field))),
                Is.EqualTo("0 4 8 12 16 20 24"));
        });
    }

    [Test]
    public void TheNativeCallsCarryTheStandardsNumbersAndTheMessageBytes()
    {
        using var driver = new PretendDriver();
        Win32J2534NativeLibrary library = driver.Library();

        uint device = library.Open();
        Assert.That(library.ReadVersion(device), Is.EqualTo(new J2534Version("fw 1", "dll 2", "04.04")));
        Assert.That(library.ReadBatteryVoltageMillivolts(device), Is.EqualTo(12_300));
        uint channel = library.Connect(device, J2534Protocol.Iso15765, 0x100, 500_000);
        var id = new J2534Message(J2534Protocol.Iso15765, 0x140, [0x18, 0xDB, 0x33, 0xF1]);
        library.StartFlowControlFilter(channel, id, id, id);
        library.StartPassFilter(channel, id, id);
        library.ClearBuffers(channel);
        library.WriteMessage(channel, id, 500);
        IReadOnlyList<J2534Message> read = library.ReadMessages(channel, 1, 200);
        library.FiveBaudInit(channel, 0x33);
        library.FastInit(channel, new J2534Message(J2534Protocol.Iso14230, 0, [0xC1, 0x33, 0xF1, 0x81]));
        library.Disconnect(channel);
        library.Close(device);
        library.Dispose();

        Assert.Multiple(() =>
        {
            Assert.That(read.Single().Data, Is.EqualTo(new byte[] { 0, 0, 7, 0xE8, 0x41 }).AsCollection);
            Assert.That(read.Single().RxStatus, Is.EqualTo(0x100u));
            Assert.That(driver.Log, Is.EqualTo(
                "open; version 1; ioctl 3 1; connect 1 6 256 500000; filter 3 flow 140:18DB33F1; filter 1 140:18DB33F1; " +
                "ioctl 7 2; ioctl 8 2; write 140:18DB33F1 500; read 1 200; ioctl 4 2 33; ioctl 5 2 0:C133F181; disconnect 2; close 1; free"));
        });
    }

    [Test]
    public void AnErrorFromTheDriverKeepsItsNumberAndNoVoltageIsNotAnError()
    {
        using var driver = new PretendDriver();
        Win32J2534NativeLibrary library = driver.Library();
        driver.Status = 0x01;
        Assert.That(library.ReadBatteryVoltageMillivolts(1), Is.Null);
        driver.Status = 0x08;
        Assert.That(Assert.Throws<J2534Exception>(() => library.ReadBatteryVoltageMillivolts(1))!.Code, Is.EqualTo(8));
        Assert.That(Assert.Throws<J2534Exception>(() => library.Open())!.Code, Is.EqualTo(8));
        driver.Status = 0x09;
        Assert.That(library.ReadMessages(1, 1, 10), Is.Empty);
        driver.Status = 0x10;
        Assert.That(library.ReadMessages(1, 1, 10), Is.Empty);
    }

    /// <summary>A system library has none of the J2534 functions, so it is refused and unloaded. No J2534 DLL is used.</summary>
    [Test]
    public void ALibraryWithoutTheFunctionsIsRefused() =>
        Assert.Throws<IOException>(() => new Win32J2534LibraryLoader().Load(Path.Combine(Environment.SystemDirectory, "kernel32.dll")));

    /// <summary>The app holds a driver's file open so that it cannot be swapped. Windows must still load it. A copy of a small system library stands in.</summary>
    [Test]
    public void ALibraryCanBeLoadedWhileItsFileIsHeldOpen()
    {
        string folder = Directory.CreateTempSubdirectory("ovl-j2534-load-").FullName;
        string copy = Path.Combine(folder, "held.dll");
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), copy);
        using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            NativeLibrary.Free(NativeLibrary.Load(copy));
        }

        Directory.Delete(folder, recursive: true);
    }

    // ---- the registry entries ----

    [Test]
    public void ARegistryEntryIsReadByItsStandardNames()
    {
        var values = new Dictionary<string, object>
        {
            ["Vendor"] = "Maker",
            ["Name"] = "Box",
            ["FunctionLibrary"] = @"C:\drivers\box.dll",
            ["ISO15765"] = 1,
            ["CAN"] = 1,
            ["ISO9141"] = 0,
        };
        J2534DriverRegistration? driver = Win32J2534RegistryCatalog.From("04.04", name => values.GetValueOrDefault(name));
        Assert.That(driver, Is.EqualTo(new J2534DriverRegistration(
            "04.04", "Maker", "Box", @"C:\drivers\box.dll", J2534Protocols.Iso15765 | J2534Protocols.Can)));
        Assert.That(Win32J2534RegistryCatalog.From("04.04", static _ => null), Is.Null);
    }

    // ---- the route ----

    [Test]
    public async Task TheRouteListsChecksAllowsAndReadsAPretendCar()
    {
        using var world = new RouteWorld();
        AdapterSearch search = await world.Route.SearchAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(world.Route.Name, Is.EqualTo("J2534 Pass-Thru"));
            Assert.That(string.Join(' ', search.Found.Select(static a => a.CanConnect)), Is.EqualTo("True False"));
            Assert.That(search.Found[1].Description, Does.Contain("32-bit").And.Contain("needs a 64-bit"));
            Assert.That(search.Found[1].Permission(), Is.Null);
            Assert.That(string.Concat(search.Found.Select(static a => a.Name + a.Description)), Does.Not.Contain(world.Folder).And.Not.Contain(".dll"));
            Assert.That(world.Loads, Is.Zero);
        });

        FoundAdapter adapter = search.Found[0];
        PermissionRequest request = adapter.Permission()!;
        Assert.That(request.Role, Is.EqualTo(DeviceRole.J2534PassThru));
        Assert.That(string.Join(' ', request.Scopes), Is.EqualTo("G3J2534Adapter G3J2534Read"));
        Assert.That(request.DeviceIdentity, Does.Match("^j2534:04\\.04:[0-9a-f]{64}$"));

        OpenDenialReason refused = OpenDenialReason.None;
        try
        {
            await adapter.CheckAsync(new CheckNotes(), CancellationToken.None);
        }
        catch (OpenRefusedException ex)
        {
            refused = ex.Reason;
        }

        Assert.That(refused, Is.EqualTo(OpenDenialReason.PolicyMissing));

        Assert.That(new PermissionWriter(world.PolicyPath, static () => DateTimeOffset.UtcNow).Allow(request).Succeeded, Is.True);
        AdapterCheck check = await adapter.CheckAsync(new CheckNotes(), CancellationToken.None);
        Assert.That(check.Volts, Is.EqualTo(12.3));

        AdapterReading reading = adapter.Reading!;
        await using var session = new ElmAcquisitionSession(reading.Profile(CarProfile.LexusIs250));
        await session.ConnectAsync(await reading.OpenAsync(CancellationToken.None), CancellationToken.None);
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        Assert.That(session.DiscoveredSupportedPids, Does.Contain((byte)0x0C));
    }

    [Test]
    public void ChoosingTheJ2534RouteOnTheCarScreenSearchesAndLoadsNothing()
    {
        // The screen uses the app's styles. Without this the test passed only after another test had loaded them.
        WorkbenchIntegrationTests.EnsureApplication();
        using var world = new RouteWorld();
        using var view = new CarLiveView(_ => { }, _ => { }, (_, _) => { }, policyPath: world.PolicyPath, j2534: world.Route)
        {
            TargetIndex = CarLiveView.J2534Target,
        };
        var adapters = (J2534AdapterView)view.HostedContent!;
        Assert.That(adapters.Found, Is.Empty);
        Assert.That(view.Permission.Request, Is.Null);
        Assert.That(world.Loads, Is.Zero);

        Pump(adapters.DetectAsync);
        Assert.That(adapters.Found, Has.Count.EqualTo(2));
        Assert.That(view.Permission.Request!.Role, Is.EqualTo(DeviceRole.J2534PassThru), "the one usable driver is chosen");
        Assert.That(adapters.ResultText, Does.Contain("Pretend"));
        view.TargetIndex = 0;
        Assert.That(adapters.IsDisposed, Is.True);
    }

    private static void Pump(Func<Task> work)
    {
        SynchronizationContext? before = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var frame = new DispatcherFrame();
            Task task = work();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    private sealed class RouteWorld : IDisposable, IJ2534DriverCatalog, IJ2534LibraryLoader
    {
        private readonly List<PretendDriver> _drivers = [];

        public RouteWorld()
        {
            Folder = Directory.CreateTempSubdirectory("ovl-j2534-car-").FullName;
            PolicyPath = Path.Combine(Folder, "permission.json");
            Route = new J2534Route(
                () => new J2534HostConfig(
                    ClosedPolicyCompositionMode.ApprovedCarReader,
                    PolicyPath,
                    this,
                    new InProcessEndpointLeaseRegistry(),
                    static () => DateTimeOffset.UtcNow,
                    CarLiveView.CurrentBuildId,
                    "test"),
                this);
        }

        public string Folder { get; }
        public string PolicyPath { get; }
        public J2534Route Route { get; }
        public int Loads { get; private set; }

        public IReadOnlyList<J2534DriverRegistration> ReadInstalled() =>
        [
            new("04.04", "Pretend", "Box", Dll("new.dll", 0x8664), J2534Protocols.Iso15765),
            new("04.04", "Pretend", "Old box", Dll("old.dll", 0x014C), J2534Protocols.Iso15765),
        ];

        public IJ2534Library Load(string functionLibraryPath)
        {
            Loads++;
            var driver = new PretendDriver { AnswersTheCar = true };
            _drivers.Add(driver);
            return driver.Library();
        }

        public void Dispose()
        {
            _drivers.ForEach(static driver => driver.Dispose());
            Directory.Delete(Folder, recursive: true);
        }

        private string Dll(string name, ushort machine)
        {
            string path = Path.Combine(Folder, name);
            if (!File.Exists(path))
            {
                var bytes = new byte[256];
                "MZ"u8.CopyTo(bytes);
                bytes[0x3C] = 0x80;
                "PE\0\0"u8.CopyTo(bytes.AsSpan(0x80));
                BitConverter.TryWriteBytes(bytes.AsSpan(0x84), machine);
                File.WriteAllBytes(path, bytes);
            }

            return path;
        }
    }

    /// <summary>The thirteen J2534 functions as managed code. The app calls them through real function pointers.</summary>
    private sealed class PretendDriver : IDisposable
    {
        private readonly Dictionary<string, Delegate> _exports;
        private readonly List<string> _log = [];
        private PassThruMessage? _reply;
        private bool _asked;

        public PretendDriver()
        {
            _exports = new()
            {
                ["PassThruOpen"] = new OpenCall(Open),
                ["PassThruClose"] = new HandleCall(id => Said($"close {id}")),
                ["PassThruReadVersion"] = new VersionCall(ReadVersion),
                ["PassThruConnect"] = new ConnectCall(Connect),
                ["PassThruDisconnect"] = new HandleCall(id => Said($"disconnect {id}")),
                ["PassThruReadMsgs"] = new MessagesCall(Read),
                ["PassThruWriteMsgs"] = new MessagesCall(Write),
                ["PassThruStartMsgFilter"] = new FilterCall(Filter),
                ["PassThruIoctl"] = new IoctlCall(Ioctl),
            };
        }

        public int Status { get; set; }

        /// <summary>Answer each request with the reply of a small invented car.</summary>
        public bool AnswersTheCar { get; init; }

        public string Log => string.Join("; ", _log);

        public Win32J2534NativeLibrary Library() => new(
            name => Marshal.GetFunctionPointerForDelegate(_exports[name]), () => _log.Add("free"));

        public void Dispose() => _exports.Clear();

        private int Said(string what)
        {
            _log.Add(what);
            return Status;
        }

        private int Open(IntPtr name, out uint device)
        {
            device = 1;
            return Said("open");
        }

        private int ReadVersion(uint device, IntPtr firmware, IntPtr dll, IntPtr api)
        {
            foreach ((IntPtr into, string text) in new[] { (firmware, "fw 1"), (dll, "dll 2"), (api, "04.04") })
            {
                byte[] bytes = [.. System.Text.Encoding.ASCII.GetBytes(text), 0];
                Marshal.Copy(bytes, 0, into, bytes.Length);
            }

            return Said($"version {device}");
        }

        private int Connect(uint device, uint protocol, uint flags, uint baud, out uint channel)
        {
            channel = 2;
            return Said($"connect {device} {protocol} {flags} {baud}");
        }

        private static string Show(IntPtr message)
        {
            var value = Marshal.PtrToStructure<PassThruMessage>(message);
            return $"{value.TxFlags:X}:{Convert.ToHexString(value.Data, 0, (int)value.DataSize)}";
        }

        private int Filter(uint channel, uint type, IntPtr mask, IntPtr pattern, IntPtr flow, out uint id)
        {
            id = 1;
            return Said($"filter {type} {(flow == IntPtr.Zero ? string.Empty : "flow ")}{Show(pattern)}");
        }

        private int Write(uint channel, IntPtr message, ref uint count, uint timeout)
        {
            var value = Marshal.PtrToStructure<PassThruMessage>(message);
            if (AnswersTheCar)
            {
                _asked = true;
                string? answer = Convert.ToHexString(value.Data, 4, (int)value.DataSize - 4) switch
                {
                    "0100" => "410000180000",
                    _ => null,
                };
                _reply = answer is null ? null : Message([0, 0, 7, 0xE8, .. Convert.FromHexString(answer)], 0);
            }

            return Said($"write {Show(message)} {timeout}");
        }

        private int Read(uint channel, IntPtr message, ref uint count, uint timeout)
        {
            _log.Add($"read {count} {timeout}");
            PassThruMessage? reply = AnswersTheCar ? _reply : Message([0, 0, 7, 0xE8, 0x41], 0x100);
            _reply = null;
            count = 0;
            if (Status != 0)
            {
                return Status;
            }

            if (reply is { } value && (!AnswersTheCar || _asked))
            {
                Marshal.StructureToPtr(value, message, fDeleteOld: false);
                count = 1;
                return 0;
            }

            return 0x10;
        }

        private static PassThruMessage Message(byte[] bytes, uint rxStatus)
        {
            var data = new byte[4128];
            bytes.CopyTo(data, 0);
            return new PassThruMessage { ProtocolId = 6, RxStatus = rxStatus, DataSize = (uint)bytes.Length, Data = data };
        }

        private int Ioctl(uint handle, uint ioctl, IntPtr input, IntPtr output)
        {
            string detail = string.Empty;
            if (ioctl == 3 && Status == 0)
            {
                Marshal.WriteInt32(output, 12_300);
            }
            else if (ioctl == 4)
            {
                var bytes = Marshal.PtrToStructure<PassThruByteArray>(input);
                detail = $" {Marshal.ReadByte(bytes.BytePointer):X2}";
            }
            else if (ioctl == 5)
            {
                detail = $" {Show(input)}";
            }

            return Said($"ioctl {ioctl} {handle}{detail}");
        }
    }
}
#endif
