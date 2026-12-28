using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.TestSupport;

/// <summary>
/// The native car-reader program (real firmware logic plus an invented car) behind a fake USB port, with a temporary
/// authorization file. No physical port is listed or opened.
/// </summary>
internal sealed class PretendCarBench : IDisposable
{
    public const string BuildId = "synthetic-car-build";
    private const string Device = @"USB\VID_303A&PID_1001\SYNTH_CAR_READER";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ovl-car-" + Guid.NewGuid().ToString("N"));
    private readonly string[] _arguments;

    public PretendCarBench(params string[] arguments)
    {
        _arguments = arguments;
        Directory.CreateDirectory(_directory);
        Config = ClosedPolicyHostConfig.CreateCarReaderComposition(
            PolicyPath, new Inventory(), new Factory(this), BuildId, new InProcessEndpointLeaseRegistry(), () => Now);
        ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.Select(new Inventory(), "COM9", 1);
        Assert.That(selected.IsFound, Is.True, selected.FailureMessage);
        Endpoint = selected.Descriptor!;
    }

    public string Workspace => Path.Combine(_directory, "workspace");
    public string PolicyPath => Path.Combine(_directory, OpenPolicyLocation.FileName);
    public ClosedPolicyHostConfig Config { get; }
    public ClosedPolicyEndpointDescriptor Endpoint { get; }
    public DateTimeOffset Now { get; set; } = new(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);
    public int OpenCount { get; private set; }
    public Process? Board { get; private set; }

    /// <summary>
    /// What really happened on the pretend bus, written by the simulator at the bus itself and not by the reader:
    /// START listen, START active, STOP, and SEND with address, length and data. Kept over several connections.
    /// </summary>
    public string[] Witnessed()
    {
        if (!File.Exists(WitnessPath))
        {
            return [];
        }

        using var file = new FileStream(WitnessPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        string text = reader.ReadToEnd();
        return text[..(text.LastIndexOf('\n') + 1)].Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private string WitnessPath => Path.Combine(_directory, "bus-witness.txt");

    public PretendCarBench Grant(OpenScope scope, string buildId = BuildId)
    {
        File.WriteAllText(
            PolicyPath,
            $$"""
            {"schema":"{{OpenPolicy.SchemaId}}","grants":[{"scope":"{{scope}}","role":"UsbCaptureBridge",
            "deviceIdentity":{{JsonSerializer.Serialize(Device)}},"buildId":"{{buildId}}","reviewedBy":"synthetic-reviewer",
            "issuedUtc":"{{Now.AddHours(-1):yyyy-MM-ddTHH:mm:ss}}Z","expiresUtc":"{{Now.AddHours(2):yyyy-MM-ddTHH:mm:ss}}Z"}]}
            """);
        return this;
    }

    public void Dispose()
    {
        StopBoard();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Like pulling the USB cable.</summary>
    public void StopBoard()
    {
        if (Board is { } board)
        {
            Board = null;
            if (!board.HasExited)
            {
                board.Kill();
                board.WaitForExit(5000);
            }

            board.Dispose();
        }
    }

    private static string FindProgram()
    {
        DirectoryInfo? directory = new(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenVehicleLab.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.That(directory, Is.Not.Null, "Repository root not found.");
        string source = Path.Combine(directory!.FullName, "firmware", "app", "car_reader");
        string program = Path.Combine(source, "build", OperatingSystem.IsWindows() ? "ovl_car_reader_sim.exe" : "ovl_car_reader_sim");
        Assert.That(File.Exists(program), Is.True, "Native car-reader program not found. Run tools/build-native-fixtures.ps1.");
        foreach (string file in new[]
                 {
                     Path.Combine(source, "src", "car_reader.cpp"),
                     Path.Combine(source, "tests", "car_reader_sim.cpp"),
                     Path.Combine(source, "..", "pretend_car", "src", "pretend_car.cpp"),
                     Path.Combine(source, "..", "..", "protocol", "include", "ovl", "car_read_table.hpp"),
                 })
        {
            Assert.That(
                File.GetLastWriteTimeUtc(program),
                Is.GreaterThanOrEqualTo(File.GetLastWriteTimeUtc(file)),
                $"Native car-reader program is older than {Path.GetFileName(file)}. Run tools/build-native-fixtures.ps1.");
        }

        return program;
    }

    private sealed class Inventory : IPnpPortInventoryProvider
    {
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() =>
            [new PnpPortInventoryEntry("COM9", Device, 1000, HardwareDescription: "USB JTAG/serial debug unit")];
    }

    private sealed class Factory(PretendCarBench bench) : IClosedPolicyTransportFactory
    {
        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize) =>
            new Port(bench);
    }

    private sealed class Port(PretendCarBench bench) : IClosedPolicyTransport
    {
        public Stream BaseStream { get; private set; } = Stream.Null;
        public int BytesToRead => 0;

        public void Open()
        {
            bench.OpenCount++;
            var start = new ProcessStartInfo(FindProgram())
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            foreach (string argument in (string[])["--witness", bench.WitnessPath, .. bench._arguments])
            {
                start.ArgumentList.Add(argument);
            }

            bench.StopBoard();
            bench.Board = Process.Start(start)!;
            BaseStream = new Duplex(bench.Board.StandardOutput.BaseStream, bench.Board.StandardInput.BaseStream);
        }

        public void Dispose() => bench.StopBoard();
    }

    private sealed class Duplex(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            input.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count)
        {
            output.Write(buffer, offset, count);
            output.Flush();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await output.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
