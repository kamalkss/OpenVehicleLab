using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Integrity;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.TestSupport;

namespace OpenVehicleLab.Protocol.Tests.Parsing;

[TestFixture]
public sealed class WireStreamParserTests
{
    [Test]
    public void SplitsAtEveryPossibleByteBoundaryAndPreservesExactMessage()
    {
        byte[] wire = EncodeSampleHello(bootId: 0x0102030405060708UL, seq: 1UL, ticks: 100UL);

        for (int split = 1; split < wire.Length; split++)
        {
            var parser = new WireStreamParser();
            var results = new List<WireParseResult>();

            parser.Feed(wire.AsSpan(0, split), results.Add);
            Assert.That(results.Count, Is.EqualTo(0));
            Assert.That(parser.HasBufferedPartialFrame, Is.True);

            parser.Feed(wire.AsSpan(split), results.Add);
            Assert.That(results.Count, Is.EqualTo(1));
            Assert.That(results[0].Status, Is.EqualTo(WireParseStatus.Ok));
            Assert.That(results[0].Message, Is.InstanceOf<HelloMessage>());
            Assert.That(parser.HasBufferedPartialFrame, Is.False);
            Assert.That(parser.ValidFrameCount, Is.EqualTo(1L));
            Assert.That(parser.ErrorCount, Is.EqualTo(0L));
        }
    }

    [Test]
    public void ResynchronizesAfterConsoleNoiseCorruptionAndOversizeInput()
    {
        byte[] valid = EncodeSampleHello(bootId: 99UL, seq: 1UL, ticks: 500UL);
        byte[] consoleNoise = "ESP-ROM:esp32s3-20210327\r\n"u8.ToArray();
        byte[] oversize = Enumerable.Repeat((byte)0x42, WireConstants.MaxCobsEncodedBytes + 50).ToArray();

        var parser = new WireStreamParser();
        var results = new List<WireParseResult>();

        // Feed console noise + delimiter, then oversize + delimiter, then consecutive empty delimiters, then valid frame
        parser.Feed(consoleNoise, results.Add);
        parser.Feed([0x00, 0x00, 0x00], results.Add);
        parser.Feed(oversize, results.Add);
        parser.Feed([0x00], results.Add);
        parser.Feed(valid, results.Add);

        Assert.That(results.Count, Is.EqualTo(3));
        Assert.That(results[0].Status, Is.Not.EqualTo(WireParseStatus.Ok));
        Assert.That(results[1].Status, Is.EqualTo(WireParseStatus.FrameTooLarge));
        Assert.That(results[2].Status, Is.EqualTo(WireParseStatus.Ok));
        Assert.That(results[2].Header.BootId, Is.EqualTo(99UL));
        Assert.That(parser.ValidFrameCount, Is.EqualTo(1L));
        Assert.That(parser.ErrorCount, Is.EqualTo(2L));
    }

    [Test]
    public void CompleteStreamReportsTruncatedAndOversizeEofExactlyOnceAndRecoversCleanly()
    {
        byte[] valid = EncodeSampleHello(bootId: 7UL, seq: 1UL, ticks: 10UL);
        var parser = new WireStreamParser();
        var results = new List<WireParseResult>();

        // Empty parser -> false
        Assert.That(parser.CompleteStream(out WireParseResult? eof), Is.False);
        Assert.That(eof, Is.Null);
        Assert.That(parser.ErrorCount, Is.EqualTo(0L));

        // Clean terminated frame -> false
        parser.Feed(valid, results.Add);
        Assert.That(results.Count, Is.EqualTo(1));
        Assert.That(parser.CompleteStream(out eof), Is.False);
        Assert.That(eof, Is.Null);
        Assert.That(parser.ErrorCount, Is.EqualTo(0L));

        // Partial unterminated frame -> true with TruncatedFrame
        parser.Feed(valid.AsSpan(0, 12), results.Add);
        Assert.That(parser.HasBufferedPartialFrame, Is.True);
        Assert.That(parser.CompleteStream(out eof), Is.True);
        Assert.That(eof, Is.Not.Null);
        Assert.That(eof!.Status, Is.EqualTo(WireParseStatus.TruncatedFrame));
        Assert.That(parser.HasBufferedPartialFrame, Is.False);
        Assert.That(parser.ErrorCount, Is.EqualTo(1L));

        // Repeated call -> false
        Assert.That(parser.CompleteStream(out eof), Is.False);
        Assert.That(eof, Is.Null);
        Assert.That(parser.ErrorCount, Is.EqualTo(1L));

        // Unterminated oversize frame -> true with FrameTooLarge
        byte[] oversize = Enumerable.Repeat((byte)0x55, WireConstants.MaxCobsEncodedBytes + 10).ToArray();
        parser.Feed(oversize, results.Add);
        Assert.That(parser.CompleteStream(out eof), Is.True);
        Assert.That(eof, Is.Not.Null);
        Assert.That(eof!.Status, Is.EqualTo(WireParseStatus.FrameTooLarge));
        Assert.That(parser.ErrorCount, Is.EqualTo(2L));

        // Clean recovery after CompleteStream
        parser.Feed(valid, results.Add);
        Assert.That(results.Count, Is.EqualTo(2));
        Assert.That(results[1].Status, Is.EqualTo(WireParseStatus.Ok));
        Assert.That(parser.ValidFrameCount, Is.EqualTo(2L));

        // Reset clears counters and buffered state
        parser.Feed(valid.AsSpan(0, 5), results.Add);
        parser.Reset();
        Assert.That(parser.HasBufferedPartialFrame, Is.False);
        Assert.That(parser.ValidFrameCount, Is.EqualTo(0L));
        Assert.That(parser.ErrorCount, Is.EqualTo(0L));
    }

    [Test]
    public void NegativeMatrixRejectsInvalidHeaderHelloObservationDeviceStatusAndErrorFrames()
    {
        byte[] outBuf = new byte[WireConstants.MaxWireFrameBytes];

        // Header: encode rejects bootId == 0 and transportSeq == 0
        Assert.That(
            WireFrameCodec.EncodeMessage(new ErrorMessage(1, 0), bootId: 0, transportSequence: 1, deviceTicks: 10, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidHeader));
        Assert.That(
            WireFrameCodec.EncodeMessage(new ErrorMessage(1, 0), bootId: 1, transportSequence: 0, deviceTicks: 10, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidHeader));

        // Header raw decode checks: unsupported major, unsupported minor, unknown type, nonzero flags, zero boot_id, zero seq, length mismatch
        byte[] validErrPayload = [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.That(DecodeRaw(major: 2, minor: 0, type: 4, flags: 0, declaredLen: 8, bootId: 1, seq: 1, ticks: 1, validErrPayload).Status,
            Is.EqualTo(WireParseStatus.UnsupportedVersion));
        Assert.That(DecodeRaw(major: 1, minor: 1, type: 4, flags: 0, declaredLen: 8, bootId: 1, seq: 1, ticks: 1, validErrPayload).Status,
            Is.EqualTo(WireParseStatus.UnsupportedVersion));
        Assert.That(DecodeRaw(major: 1, minor: 0, type: 99, flags: 0, declaredLen: 8, bootId: 1, seq: 1, ticks: 1, validErrPayload).Status,
            Is.EqualTo(WireParseStatus.InvalidMessageType));
        Assert.That(DecodeRaw(major: 1, minor: 0, type: 4, flags: 1, declaredLen: 8, bootId: 1, seq: 1, ticks: 1, validErrPayload).Status,
            Is.EqualTo(WireParseStatus.InvalidHeader));
        Assert.That(DecodeRaw(major: 1, minor: 0, type: 4, flags: 0, declaredLen: 8, bootId: 0, seq: 1, ticks: 1, validErrPayload).Status,
            Is.EqualTo(WireParseStatus.InvalidHeader));
        Assert.That(DecodeRaw(major: 1, minor: 0, type: 4, flags: 0, declaredLen: 8, bootId: 1, seq: 0, ticks: 1, validErrPayload).Status,
            Is.EqualTo(WireParseStatus.InvalidHeader));
        Assert.That(DecodeRaw(major: 1, minor: 0, type: 4, flags: 0, declaredLen: 7, bootId: 1, seq: 1, ticks: 1, validErrPayload).Status,
            Is.EqualTo(WireParseStatus.LengthMismatch));

        // Hello payload negative matrix (tick_frequency_hz == 0, > Int64.MaxValue, resolution_ticks > Int64.MaxValue, unsupported caps/origin, wrong len)
        Assert.That(
            WireFrameCodec.EncodeMessage(new HelloMessage(0, 0, 1, WireConstants.OriginSynthetic), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(
            WireFrameCodec.EncodeMessage(new HelloMessage((ulong)long.MaxValue + 1UL, 0, 1, WireConstants.OriginSynthetic), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(
            WireFrameCodec.EncodeMessage(new HelloMessage(100, (ulong)long.MaxValue + 1UL, 1, WireConstants.OriginSynthetic), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(
            WireFrameCodec.EncodeMessage(new HelloMessage(100, 1, 0x02, WireConstants.OriginSynthetic), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(
            WireFrameCodec.EncodeMessage(new HelloMessage(100, 1, 1, 0x99), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(DecodeRaw(1, 0, 1, 0, 19, 1, 1, 1, new byte[19]).Status,
            Is.EqualTo(WireParseStatus.InvalidPayload));

        // SyntheticObservation negative matrix
        byte[] eightBytes = [1, 2, 3, 4, 5, 6, 7, 8];
        Assert.That(
            WireFrameCodec.EncodeMessage(new SyntheticObservationMessage(0, 1, 1, [.. eightBytes]), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(
            WireFrameCodec.EncodeMessage(new SyntheticObservationMessage(1, 0, 1, [.. eightBytes]), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(
            WireFrameCodec.EncodeMessage(new SyntheticObservationMessage(1, 1, 2, [.. eightBytes]), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(
            WireFrameCodec.EncodeMessage(new SyntheticObservationMessage(1, 1, 1, [1, 2, 3]), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(DecodeRaw(1, 0, 2, 0, 11, 1, 1, 1, new byte[11]).Status,
            Is.EqualTo(WireParseStatus.InvalidPayload));

        // DeviceStatus negative matrix
        Assert.That(
            WireFrameCodec.EncodeMessage(new DeviceStatusMessage(0, 0, 0, (WireDeviceState)0), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(
            WireFrameCodec.EncodeMessage(new DeviceStatusMessage(0, 0, 0, (WireDeviceState)99), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(DecodeRaw(1, 0, 3, 0, 20, 1, 1, 1, new byte[20]).Status,
            Is.EqualTo(WireParseStatus.InvalidPayload));

        // Error negative matrix
        Assert.That(
            WireFrameCodec.EncodeMessage(new ErrorMessage(0, 1), 1, 1, 1, outBuf, out _),
            Is.EqualTo(WireParseStatus.InvalidPayload));
        Assert.That(DecodeRaw(1, 0, 4, 0, 7, 1, 1, 1, new byte[7]).Status,
            Is.EqualTo(WireParseStatus.InvalidPayload));
    }

    [Test]
    public void PriorEmittedObservationPayloadCannotMutateWhenSubsequentFramesAreParsed()
    {
        byte[] raw1 = [0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x00];
        byte[] raw2 = [0x02, 0x00, 0xE2, 0x04, 0x00, 0x00, 0x00, 0x00];

        Span<byte> buf1 = stackalloc byte[WireConstants.MaxWireFrameBytes];
        Span<byte> buf2 = stackalloc byte[WireConstants.MaxWireFrameBytes];
        Assert.That(WireFrameCodec.EncodeMessage(new SyntheticObservationMessage(1, 1, 1, [.. raw1]), 1, 1, 100, buf1, out int len1), Is.EqualTo(WireParseStatus.Ok));
        Assert.That(WireFrameCodec.EncodeMessage(new SyntheticObservationMessage(2, 2, 1, [.. raw2]), 1, 2, 200, buf2, out int len2), Is.EqualTo(WireParseStatus.Ok));

        var parser = new WireStreamParser();
        var results = new List<WireParseResult>();
        parser.Feed(buf1[..len1], results.Add);
        parser.Feed(buf2[..len2], results.Add);

        Assert.That(results.Count, Is.EqualTo(2));
        var obs1 = (SyntheticObservationMessage)results[0].Message!;
        var obs2 = (SyntheticObservationMessage)results[1].Message!;
        Assert.That(obs1.RawPayload.ToArray(), Is.EqualTo(raw1));
        Assert.That(obs2.RawPayload.ToArray(), Is.EqualTo(raw2));
    }

    [Test]
    public void BoundedDeterministicFuzzNeverThrowsOrGrowsUnbounded()
    {
        ulong state = 0xCAFEBABE12345678UL;
        byte[] fuzz = new byte[50_000];
        for (int i = 0; i < fuzz.Length; i++)
        {
            state += 0x9E3779B97F4A7C15UL;
            ulong z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            fuzz[i] = (byte)((z ^ (z >> 31)) & 0xFF);
        }

        var parser = new WireStreamParser();
        int callbacks = 0;
        parser.Feed(fuzz, _ => callbacks++);

        Assert.That(callbacks, Is.GreaterThan(0));
        Assert.That(parser.ErrorCount, Is.GreaterThan(0L));
    }

    [Test]
    public async Task ProtocolAssemblyHasZeroEvaluatedProjectAndNuGetDependencies()
    {
        AssemblyMetadataAttribute? attr = typeof(WireStreamParserTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "OpenVehicleLab.RepositoryRoot", StringComparison.Ordinal));
        string repoRoot = Path.GetFullPath(attr?.Value ?? throw new InvalidOperationException("Missing RepositoryRoot metadata."));
        string csprojPath = Path.Combine(repoRoot, "src", "OpenVehicleLab.Protocol", "OpenVehicleLab.Protocol.csproj");

        string dotnetExe = ResolveDotnetExecutable();
        BinaryProcessResult result = await BinaryProcessRunner.RunAsync(
            dotnetExe,
            ["msbuild", csprojPath, "-nologo", "-getItem:ProjectReference,PackageReference,Reference"],
            timeout: TimeSpan.FromSeconds(15));

        Assert.That(result.ExitCode, Is.EqualTo(0), $"dotnet msbuild failed: {result.StandardError}");

        using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(result.StandardOutput));
        JsonElement items = doc.RootElement.GetProperty("Items");
        Assert.That(items.GetProperty("ProjectReference").GetArrayLength(), Is.EqualTo(0),
            "OpenVehicleLab.Protocol must have zero evaluated ProjectReference items.");
        Assert.That(items.GetProperty("PackageReference").GetArrayLength(), Is.EqualTo(0),
            "OpenVehicleLab.Protocol must have zero evaluated PackageReference items.");
        Assert.That(items.GetProperty("Reference").GetArrayLength(), Is.EqualTo(0),
            "OpenVehicleLab.Protocol must have zero evaluated third-party Reference items.");
    }

    private static WireParseResult DecodeRaw(
        byte major,
        byte minor,
        byte type,
        byte flags,
        ushort declaredLen,
        ulong bootId,
        ulong seq,
        ulong ticks,
        ReadOnlySpan<byte> payload)
    {
        byte[] decoded = new byte[WireConstants.HeaderBytes + payload.Length + WireConstants.CrcBytes];
        decoded[0] = major;
        decoded[1] = minor;
        decoded[2] = type;
        decoded[3] = flags;
        BinaryPrimitives.WriteUInt16LittleEndian(decoded.AsSpan(4, 2), declaredLen);
        BinaryPrimitives.WriteUInt16LittleEndian(decoded.AsSpan(6, 2), 0);
        BinaryPrimitives.WriteUInt64LittleEndian(decoded.AsSpan(8, 8), bootId);
        BinaryPrimitives.WriteUInt64LittleEndian(decoded.AsSpan(16, 8), seq);
        BinaryPrimitives.WriteUInt64LittleEndian(decoded.AsSpan(24, 8), ticks);
        payload.CopyTo(decoded.AsSpan(WireConstants.HeaderBytes));
        uint crc = Crc32C.Compute(decoded.AsSpan(0, WireConstants.HeaderBytes + payload.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(decoded.AsSpan(WireConstants.HeaderBytes + payload.Length, 4), crc);

        byte[] cobs = new byte[WireConstants.MaxCobsEncodedBytes];
        Assert.That(CobsCodec.Encode(decoded, cobs, out int cobsLen), Is.EqualTo(WireParseStatus.Ok));
        return WireFrameCodec.DecodeCobsFrame(cobs.AsSpan(0, cobsLen));
    }

    private static byte[] EncodeSampleHello(ulong bootId, ulong seq, ulong ticks)
    {
        byte[] buf = new byte[WireConstants.MaxWireFrameBytes];
        WireParseStatus status = WireFrameCodec.EncodeMessage(
            new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic),
            bootId, seq, ticks, buf, out int len);
        Assert.That(status, Is.EqualTo(WireParseStatus.Ok));
        return buf[..len];
    }

    private static string ResolveDotnetExecutable()
    {
        string exeName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir, exeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("Could not locate dotnet executable on PATH.");
    }
}
