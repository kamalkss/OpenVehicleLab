using System.Globalization;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.TestSupport;

namespace OpenVehicleLab.Protocol.Tests.Interoperability;

[TestFixture]
public sealed class WireV11CodecAndInteropTests
{
    [Test]
    public void StrictV10ParserRejectsV11WhileV11OptInDecodesAndReEncodesBitForBit()
    {
        const ulong bootId = 0x1122334455667788UL;
        var hello = new HelloMessage(
            1_000_000,
            1,
            WireConstants.CapabilityPassiveCanListenOnly,
            WireConstants.OriginPhysical);
        var canStd = new CanFrameObservationMessage(
            1,
            1,
            0x7DF,
            CanFrameOptions.None,
            8,
            [0x02, 0x01, 0x0C, 0x00, 0x00, 0x00, 0x00, 0x00]);
        var canExtRtr = new CanFrameObservationMessage(
            2,
            1,
            0x18DAF110,
            CanFrameOptions.ExtendedId | CanFrameOptions.RemoteTransmissionRequest,
            4,
            []);
        var hb = new ClockHeartbeatMessage(2, 1, 3, 0, 4, 64);

        byte[] encoded = new byte[WireConstants.MaxWireFrameBytes];
        Assert.That(
            WireFrameCodec.EncodeMessage(hello, bootId, 1, 100, encoded, out int len, WireConstants.ProtocolMinorV11),
            Is.EqualTo(WireParseStatus.Ok));

        // Default strict v1.0 parser must reject v1.1 Hello cleanly
        WireParseResult strictResult = WireFrameCodec.DecodeCobsFrame(encoded.AsSpan(0, len - 1));
        Assert.That(strictResult.Status, Is.EqualTo(WireParseStatus.UnsupportedVersion));

        // Strict v1.0 encoder must also refuse emitting CanFrameObservation or Physical Hello
        Assert.That(
            WireFrameCodec.EncodeMessage(canStd, bootId, 2, 200, encoded, out _, WireConstants.ProtocolMinor),
            Is.EqualTo(WireParseStatus.InvalidMessageType));

        // v1.1 stream parser round-trip across 1-byte fragments
        using var stream = new MemoryStream();
        WriteV11(stream, hello, bootId, 1, 100);
        WriteV11(stream, canStd, bootId, 2, 2500);
        WriteV11(stream, canExtRtr, bootId, 3, 5000);
        WriteV11(stream, hb, bootId, 4, 1_000_100);

        var parser = new WireStreamParser(WireConstants.ProtocolMinorV11);
        var frames = new List<WireParseResult>();
        foreach (byte b in stream.ToArray())
        {
            parser.Feed([b], frames.Add);
        }

        Assert.That(parser.CompleteStream(out _), Is.False);
        Assert.That(parser.ErrorCount, Is.EqualTo(0L));
        Assert.That(frames.Count, Is.EqualTo(4));
        Assert.That(frames.All(static f => f.Status == WireParseStatus.Ok), Is.True);
        Assert.That(frames[0].Message, Is.EqualTo(hello));
        var parsedStd = (CanFrameObservationMessage)frames[1].Message!;
        Assert.That(parsedStd.CanId, Is.EqualTo(0x7DFU));
        Assert.That(parsedStd.Data.ToArray(), Is.EqualTo(canStd.Data.ToArray()));
        var parsedExt = (CanFrameObservationMessage)frames[2].Message!;
        Assert.That(parsedExt.CanId, Is.EqualTo(0x18DAF110U));
        Assert.That(parsedExt.Dlc, Is.EqualTo((byte)4));
        Assert.That(parsedExt.Data.Length, Is.EqualTo(0));
        Assert.That(frames[3].Message, Is.EqualTo(hb));
    }

    [Test]
    public async Task NativeCppProduceCanStreamsIntoCSharpV11ParserAndReverseCSharpToCppDecodeV11()
    {
        string producerPath = ResolveNativeProducerPath();

        BinaryProcessResult produceResult = await BinaryProcessRunner.RunAsync(
            producerPath,
            ["--produce-can"],
            maxStdoutBytes: BinaryProcessRunner.DefaultMaxStdoutBytes,
            timeout: TimeSpan.FromSeconds(10));

        Assert.That(produceResult.ExitCode, Is.EqualTo(0), $"Native --produce-can failed: {produceResult.StandardError}");

        var parser = new WireStreamParser(WireConstants.ProtocolMinorV11);
        var frames = new List<WireParseResult>();
        parser.Feed(produceResult.StandardOutput, frames.Add);
        Assert.That(parser.CompleteStream(out _), Is.False);
        Assert.That(parser.ErrorCount, Is.EqualTo(0L));
        Assert.That(frames.Count, Is.EqualTo(5));
        Assert.That(frames[0].Message, Is.InstanceOf<HelloMessage>());
        Assert.That(((HelloMessage)frames[0].Message!).OriginTag, Is.EqualTo(WireConstants.OriginPhysical));
        Assert.That(frames[1].Message, Is.InstanceOf<CanFrameObservationMessage>());
        Assert.That(frames[2].Message, Is.InstanceOf<CanFrameObservationMessage>());
        Assert.That(frames[3].Message, Is.InstanceOf<ClockHeartbeatMessage>());
        Assert.That(frames[4].Message, Is.InstanceOf<DeviceStatusMessage>());

        // Reverse direction: C# v1.1 bytes -> C++ --decode-v11
        BinaryProcessResult decodeResult = await BinaryProcessRunner.RunAsync(
            producerPath,
            ["--decode-v11"],
            maxStdoutBytes: BinaryProcessRunner.DefaultMaxStdoutBytes,
            timeout: TimeSpan.FromSeconds(10),
            standardInput: produceResult.StandardOutput);

        Assert.That(decodeResult.ExitCode, Is.EqualTo(0));
        string stdoutText = Encoding.ASCII.GetString(decodeResult.StandardOutput);
        string[] lines = stdoutText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        Assert.That(lines.Length, Is.EqualTo(5));
        Assert.That(lines.All(static line => line.StartsWith("OK ", StringComparison.Ordinal)), Is.True);
        Assert.That(lines[1], Does.StartWith($"OK {(int)WireMessageType.CanFrameObservation} "));
        Assert.That(lines[3], Does.StartWith($"OK {(int)WireMessageType.ClockHeartbeat} "));
    }

    private static void WriteV11(Stream stream, WireMessage msg, ulong bootId, ulong seq, ulong ticks)
    {
        byte[] buf = new byte[WireConstants.MaxWireFrameBytes];
        WireParseStatus status = WireFrameCodec.EncodeMessage(
            msg,
            bootId,
            seq,
            ticks,
            buf,
            out int written,
            WireConstants.ProtocolMinorV11);
        Assert.That(status, Is.EqualTo(WireParseStatus.Ok));
        stream.Write(buf, 0, written);
    }

    private static string ResolveNativeProducerPath()
    {
        string? envOverride = Environment.GetEnvironmentVariable("OVL_NATIVE_PRODUCER_PATH");
        if (!string.IsNullOrWhiteSpace(envOverride) && File.Exists(envOverride))
        {
            return envOverride;
        }

        string exeName = OperatingSystem.IsWindows() ? "ovl_wire_fixture_producer.exe" : "ovl_wire_fixture_producer";
        string? repoRoot = typeof(WireV11CodecAndInteropTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "OpenVehicleLab.RepositoryRoot")?.Value;
        string root = string.IsNullOrWhiteSpace(repoRoot) ? Directory.GetCurrentDirectory() : Path.GetFullPath(repoRoot);
        string candidate = Path.Combine(root, "firmware", "protocol", "build", exeName);
        if (!File.Exists(candidate))
        {
            Assert.Fail($"Compiled native C++ producer not found at '{candidate}'.");
        }
        return candidate;
    }
}
