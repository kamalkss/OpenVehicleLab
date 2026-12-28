using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Integrity;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.TestSupport;

namespace OpenVehicleLab.Protocol.Tests.Interoperability;

[TestFixture]
public sealed class GoldenVectorAndNativeInteropTests
{
    [Test]
    public void CSharpCodecMatchesAllIndependentPythonGoldenVectorsBitForBit()
    {
        string repoRoot = FindRepositoryRoot();
        string fixturePath = Path.Combine(repoRoot, "fixtures", "synthetic", "wire-v1", "golden_vectors.json");
        Assert.That(File.Exists(fixturePath), Is.True, $"Missing golden fixture at '{fixturePath}'.");

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(fixturePath));
        string expectedKat = doc.RootElement.GetProperty("crc32c_kat_123456789").GetString()!;
        Assert.That(Crc32C.Compute("123456789"u8).ToString("x8", CultureInfo.InvariantCulture), Is.EqualTo(expectedKat));

        JsonElement vectors = doc.RootElement.GetProperty("vectors");
        Assert.That(vectors.GetArrayLength(), Is.EqualTo(15));

        foreach (JsonElement vec in vectors.EnumerateArray())
        {
            string name = vec.GetProperty("name").GetString()!;
            string expectedStatusName = vec.GetProperty("expected_status").GetString()!;
            byte[] wireBytes = Convert.FromHexString(vec.GetProperty("wire_hex").GetString()!);

            var parser = new WireStreamParser();
            var parsed = new List<WireParseResult>();
            foreach (byte b in wireBytes)
            {
                parser.Feed([b], parsed.Add);
            }

            Assert.That(parser.CompleteStream(out _), Is.False, $"Vector '{name}' left unexpected trailing bytes.");
            Assert.That(parsed.Count, Is.EqualTo(1), $"Vector '{name}' should yield exactly 1 parse result.");
            Assert.That(parsed[0].Status.ToString(), Is.EqualTo(expectedStatusName), $"Vector '{name}' status mismatch.");

            if (parsed[0].Status == WireParseStatus.Ok)
            {
                byte[] reEncoded = new byte[WireConstants.MaxWireFrameBytes];
                WireParseStatus encStatus = WireFrameCodec.EncodeMessage(
                    parsed[0].Message!,
                    parsed[0].Header.BootId,
                    parsed[0].Header.TransportSequence,
                    parsed[0].Header.DeviceTicks,
                    reEncoded,
                    out int written);

                Assert.That(encStatus, Is.EqualTo(WireParseStatus.Ok), $"Re-encode failed for '{name}'.");
                Assert.That(
                    reEncoded.AsSpan(0, written).ToArray(),
                    Is.EqualTo(wireBytes),
                    $"C# re-encoded bytes differ from Python golden vector '{name}'.");
            }
        }
    }

    [Test]
    public async Task RealCompiledNativeCppProducerStreamsIntoCSharpParserAndMapsToCoreEvidence()
    {
        string producerPath = ResolveFreshNativeProducerPath();

        // 1. Execute the ACTUAL compiled native C++17 binary via bounded BinaryProcessRunner
        BinaryProcessResult runResult = await BinaryProcessRunner.RunAsync(
            producerPath,
            [],
            maxStdoutBytes: BinaryProcessRunner.DefaultMaxStdoutBytes,
            timeout: TimeSpan.FromSeconds(10));

        Assert.That(runResult.ExitCode, Is.EqualTo(0), $"Native C++ producer failed: {runResult.StandardError}");
        byte[] nativeWireStream = runResult.StandardOutput;
        Assert.That(nativeWireStream.Length, Is.GreaterThan(0));

        // 2. Feed through a controlled 3-byte fragmenting test transport into C# WireStreamParser
        var parser = new WireStreamParser();
        var frames = new List<WireParseResult>();
        for (int offset = 0; offset < nativeWireStream.Length; offset += 3)
        {
            int chunk = Math.Min(3, nativeWireStream.Length - offset);
            parser.Feed(nativeWireStream.AsSpan(offset, chunk), frames.Add);
        }

        Assert.That(parser.CompleteStream(out _), Is.False, "Clean C++ stream must not leave trailing partial bytes.");
        Assert.That(parser.ErrorCount, Is.EqualTo(0L));
        Assert.That(parser.ValidFrameCount, Is.EqualTo(4L));
        Assert.That(frames.Count, Is.EqualTo(4));
        Assert.That(frames[0].Message, Is.InstanceOf<HelloMessage>());
        Assert.That(frames[1].Message, Is.InstanceOf<SyntheticObservationMessage>());
        Assert.That(frames[2].Message, Is.InstanceOf<SyntheticObservationMessage>());
        Assert.That(frames[3].Message, Is.InstanceOf<DeviceStatusMessage>());

        // 3. Map validated wire messages into OpenVehicleLab.Core evidence via strict WireMappedCoreSource
        await using var mappedSource = new WireMappedCoreSource(frames);
        AssembledEvidenceSession session = await InMemoryEvidenceAssembler.AssembleAsync(mappedSource);

        Assert.That(session.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Synthetic));
        Assert.That(session.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(session.ClockSegments.Length, Is.EqualTo(1));
        Assert.That(session.ClockSegments[0].Segment.TickFrequencyHz, Is.EqualTo(1_000_000L));
        Assert.That(session.ObservationCount, Is.EqualTo(2));

        // Verify original raw bytes from C++ survived untouched (01 00 98 0B 00 00 00 00)
        byte[] expectedRaw1 = [0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x00];
        Assert.That(session.Records[0].RawPayload!.AsSpan().ToArray(), Is.EqualTo(expectedRaw1));
        Assert.That(session.Records[0].RawPayload!.FormatId, Is.EqualTo(SyntheticRawPayloadV1.FormatId));

        string digest = CanonicalEvidenceEncoder.EncodeAndHash(session);
        Assert.That(digest, Does.StartWith(CanonicalEvidenceEncoder.DigestPrefix));
    }

    [Test]
    public async Task CSharpEncoderStreamsIntoRealNativeCppDecoderForValidAndMalformedFrames()
    {
        string producerPath = ResolveFreshNativeProducerPath();

        // Encode 5 valid messages in C#, plus 1 corrupted-CRC frame, plus 1 unterminated partial frame
        const ulong bootId = 0x1122334455667788UL;
        byte[] raw1 = [0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x00];
        byte[] raw2 = [0x02, 0x00, 0xE2, 0x04, 0x00, 0x00, 0x00, 0x00];

        using var stream = new MemoryStream();
        WriteEncoded(stream, new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId, 1, 100);
        WriteEncoded(stream, new SyntheticObservationMessage(1, 1, WireConstants.FormatSyntheticRawV1, [.. raw1]), bootId, 2, 1000);
        WriteEncoded(stream, new SyntheticObservationMessage(2, 2, WireConstants.FormatSyntheticRawV1, [.. raw2]), bootId, 3, 2000);
        WriteEncoded(stream, new DeviceStatusMessage(2, 0, 1, WireDeviceState.TerminalComplete), bootId, 4, 3000);
        WriteEncoded(stream, new ErrorMessage(7, 42), bootId, 5, 4000);

        // Append a C#-encoded frame with a flipped CRC byte
        byte[] corrupted = EncodeSingle(new ErrorMessage(1, 2), bootId, 6, 5000);
        corrupted[^2] ^= 0x01;
        stream.Write(corrupted);

        // Append an unterminated partial frame (no trailing 0x00) to prove C++ CompleteStream fires TruncatedFrame
        byte[] truncated = EncodeSingle(new ErrorMessage(3, 4), bootId, 7, 6000);
        stream.Write(truncated.AsSpan(0, 10));

        BinaryProcessResult runResult = await BinaryProcessRunner.RunAsync(
            producerPath,
            ["--decode"],
            standardInput: stream.ToArray(),
            timeout: TimeSpan.FromSeconds(10));

        Assert.That(runResult.ExitCode, Is.EqualTo(0), $"Native C++ --decode failed: {runResult.StandardError}");

        string[] lines = Encoding.UTF8.GetString(runResult.StandardOutput)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.That(lines.Length, Is.EqualTo(7), $"Unexpected native C++ decode output:\n{string.Join('\n', lines)}");
        Assert.That(lines[0], Does.StartWith($"OK 1 {bootId} 1 100 "));
        Assert.That(lines[1], Does.StartWith($"OK 2 {bootId} 2 1000 "));
        Assert.That(lines[2], Does.StartWith($"OK 2 {bootId} 3 2000 "));
        Assert.That(lines[3], Does.StartWith($"OK 3 {bootId} 4 3000 "));
        Assert.That(lines[4], Does.StartWith($"OK 4 {bootId} 5 4000 "));
        Assert.That(lines[5], Is.EqualTo("ERR CrcMismatch"));
        Assert.That(lines[6], Is.EqualTo("ERR TruncatedFrame"));
    }

    [Test]
    public async Task WireMappedCoreSourceEnforcesSingleUseAndAllSessionIntegrityInvariants()
    {
        // Single-use & disposal enforcement
        List<WireParseResult> validFrames = BuildValidSessionFrames();
        await using (var singleUse = new WireMappedCoreSource(validFrames))
        {
            AssembledEvidenceSession first = await InMemoryEvidenceAssembler.AssembleAsync(singleUse);
            Assert.That(first.ObservationCount, Is.EqualTo(1));
            await using IAsyncEnumerator<SourceEvent> second = singleUse.ReadAsync().GetAsyncEnumerator();
            Assert.ThrowsAsync<InvalidOperationException>(async () => { await second.MoveNextAsync(); });
        }

        var disposedSource = new WireMappedCoreSource(validFrames);
        await disposedSource.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => disposedSource.ReadAsync());

        // 1. Parser error in stream -> rejected
        var withParserError = new List<WireParseResult>
        {
            new(WireParseStatus.CrcMismatch, default, null)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(withParserError);

        // 2. Observation before Hello -> rejected
        var obsBeforeHello = new List<WireParseResult>
        {
            MakeOk(new SyntheticObservationMessage(1, 1, 1, [1, 0, 0, 0, 0, 0, 0, 0]), bootId: 1, seq: 1, ticks: 100)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(obsBeforeHello);

        // 3. Boot identity change mid-session -> rejected
        var bootChange = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 100),
            MakeOk(new SyntheticObservationMessage(1, 1, 1, [1, 0, 0, 0, 0, 0, 0, 0]), bootId: 2, seq: 2, ticks: 200),
            MakeOk(new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), bootId: 2, seq: 3, ticks: 300)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(bootChange);

        // 4. Conflicting second Hello -> rejected
        var conflictingHello = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 100),
            MakeOk(new HelloMessage(2_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 2, ticks: 200),
            MakeOk(new DeviceStatusMessage(0, 0, 0, WireDeviceState.TerminalComplete), bootId: 1, seq: 3, ticks: 300)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(conflictingHello);

        // 5. Backward DeviceTicks -> rejected
        var backwardTicks = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 500),
            MakeOk(new SyntheticObservationMessage(1, 1, 1, [1, 0, 0, 0, 0, 0, 0, 0]), bootId: 1, seq: 2, ticks: 400),
            MakeOk(new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), bootId: 1, seq: 3, ticks: 600)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(backwardTicks);

        // 6. DeviceTicks > long.MaxValue -> checked OverflowException
        var overflowTicks = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: (ulong)long.MaxValue + 1UL)
        };
        await AssertAssembleThrowsAsync<OverflowException>(overflowTicks);

        // 7. Non-monotonic transport_seq -> rejected
        var nonMonotonicSeq = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 2, ticks: 100),
            MakeOk(new SyntheticObservationMessage(1, 1, 1, [1, 0, 0, 0, 0, 0, 0, 0]), bootId: 1, seq: 2, ticks: 200),
            MakeOk(new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), bootId: 1, seq: 3, ticks: 300)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(nonMonotonicSeq);

        // 8. Missing DeviceStatus(TerminalComplete) -> rejected
        var missingTerminal = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 100),
            MakeOk(new SyntheticObservationMessage(1, 1, 1, [1, 0, 0, 0, 0, 0, 0, 0]), bootId: 1, seq: 2, ticks: 200)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(missingTerminal);

        // 9. Nonzero DroppedObservations -> rejected
        var nonzeroDrops = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 100),
            MakeOk(new SyntheticObservationMessage(1, 1, 1, [1, 0, 0, 0, 0, 0, 0, 0]), bootId: 1, seq: 2, ticks: 200),
            MakeOk(new DeviceStatusMessage(1, 1, 1, WireDeviceState.TerminalComplete), bootId: 1, seq: 3, ticks: 300)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(nonzeroDrops);

        // 10. ErrorMessage -> rejected
        var withErrorMsg = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 100),
            MakeOk(new ErrorMessage(1, 99), bootId: 1, seq: 2, ticks: 200)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(withErrorMsg);

        // 11. Message after DeviceStatus(TerminalComplete) -> rejected
        var afterTerminal = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 100),
            MakeOk(new DeviceStatusMessage(0, 0, 0, WireDeviceState.TerminalComplete), bootId: 1, seq: 2, ticks: 200),
            MakeOk(new SyntheticObservationMessage(1, 1, 1, [1, 0, 0, 0, 0, 0, 0, 0]), bootId: 1, seq: 3, ticks: 300)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(afterTerminal);

        // 12. Transport sequence gap (1 -> 3) -> rejected (transport-level loss cannot be marked Complete)
        var seqGap = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 100),
            MakeOk(new DeviceStatusMessage(0, 0, 0, WireDeviceState.TerminalComplete), bootId: 1, seq: 3, ticks: 200)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(seqGap);
    }

    [Test]
    public async Task FullBootFixtureRejectsReenumerationAndMissingSequenceCoverage()
    {
        await using var source = new WireMappedCoreSource(BuildValidSessionFrames());
        IAsyncEnumerable<SourceEvent> enumerable = source.ReadAsync();
        await foreach (SourceEvent item in enumerable)
        {
            Assert.That(item, Is.Not.Null);
        }

        await using IAsyncEnumerator<SourceEvent> second = enumerable.GetAsyncEnumerator();
        Assert.ThrowsAsync<InvalidOperationException>(async () => { await second.MoveNextAsync(); });

        var lateStart = new List<WireParseResult>
        {
            MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), 1, 100, 100),
            MakeOk(new DeviceStatusMessage(0, 0, 0, WireDeviceState.TerminalComplete), 1, 101, 200)
        };
        await AssertAssembleThrowsAsync<InvalidOperationException>(lateStart);

        foreach (ulong secondSequence in new ulong[] { 1, 3 })
        {
            var frames = new List<WireParseResult>
            {
                MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), 1, 1, 100),
                MakeOk(new SyntheticObservationMessage(1, 1, 1, [1, 0, 0, 0, 0, 0, 0, 0]), 1, 2, 200),
                MakeOk(new SyntheticObservationMessage(secondSequence, 2, 1, [1, 0, 0, 0, 0, 0, 0, 0]), 1, 3, 300),
                MakeOk(new DeviceStatusMessage(2, 0, 1, WireDeviceState.TerminalComplete), 1, 4, 400)
            };
            await AssertAssembleThrowsAsync<InvalidOperationException>(frames);
        }
    }

    [Test]
    [NUnit.Framework.Category("Slow")]
    public async Task BinaryProcessRunnerEnforcesExitCodeStdoutAndStderrCapsAndOverallTimeout()
    {
        string python = await ResolvePythonExecutableAsync();

        // 1. Non-zero exit code + stderr captured cleanly
        string[] nonZeroCommand = ["-c", "import sys; sys.stderr.write('simulated-failure\\n'); sys.exit(7)"];
        BinaryProcessResult nonZero = await BinaryProcessRunner.RunAsync(
            python,
            nonZeroCommand,
            timeout: TimeSpan.FromSeconds(5));
        Assert.That(nonZero.ExitCode, Is.EqualTo(7));
        Assert.That(nonZero.StandardError, Does.Contain("simulated-failure"));

        // 2. Oversize stdout triggers bounded cap failure
        InvalidOperationException stdoutLimit = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await BinaryProcessRunner.RunAsync(
                python,
                ["-c", "import sys; sys.stdout.buffer.write(b'x' * 1024)"],
                maxStdoutBytes: 16,
                timeout: TimeSpan.FromSeconds(5)))!;
        Assert.That(stdoutLimit.Message, Does.Contain("child process exit was confirmed"));

        // 3. Stderr capture remains bounded and visibly reports truncation.
        BinaryProcessResult cappedStderr = await BinaryProcessRunner.RunAsync(
            python,
            ["-c", "import sys; sys.stderr.buffer.write(b'e' * 512)"],
            maxStderrBytes: 32,
            timeout: TimeSpan.FromSeconds(5));
        Assert.That(cappedStderr.StandardError, Does.EndWith("[stderr truncated]"));

        // 4. Hanging process triggers overall timeout and process-tree kill.
        string[] sleepingCommand = ["-c", "import time; time.sleep(10)"];
        TimeoutException timeout = Assert.ThrowsAsync<TimeoutException>(async () =>
            await BinaryProcessRunner.RunAsync(
                python,
                sleepingCommand,
                timeout: TimeSpan.FromSeconds(3)))!;
        Assert.That(timeout.Message, Does.Contain("child process exit was confirmed"));
    }

    [Test]
    public void PythonDiscoveryRejectsMissingInterpreterAndInvalidOverride()
    {
        Assert.Throws<InvalidOperationException>(() =>
            FindPythonExecutable(null, string.Empty, Path.Combine(Path.GetTempPath(), "ovl-python-not-installed")));

        Assert.Throws<InvalidOperationException>(() =>
            FindPythonExecutable(Path.Combine(Path.GetTempPath(), "ovl-python-invalid.exe"), string.Empty, string.Empty));

        string invalidExecutable = Path.Combine(Path.GetTempPath(), "ovl-not-python-" + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            File.WriteAllText(invalidExecutable, "not an executable");
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await ResolvePythonExecutableAsync(invalidExecutable, string.Empty, string.Empty));
        }
        finally
        {
            File.Delete(invalidExecutable);
        }
    }

    private static async Task AssertAssembleThrowsAsync<TException>(IReadOnlyList<WireParseResult> frames)
        where TException : Exception
    {
        await using var source = new WireMappedCoreSource(frames);
        Assert.ThrowsAsync<TException>(async () =>
        {
            await foreach (var _ in source.ReadAsync())
            {
            }
        });

        // Also verify InMemoryEvidenceAssembler honestly records a non-Complete session when the source faults
        await using var assembleSource = new WireMappedCoreSource(frames);
        AssembledEvidenceSession session = await InMemoryEvidenceAssembler.AssembleAsync(assembleSource);
        Assert.That(session.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
    }

    private static List<WireParseResult> BuildValidSessionFrames() =>
    [
        MakeOk(new HelloMessage(1_000_000, 1, 1, WireConstants.OriginSynthetic), bootId: 1, seq: 1, ticks: 100),
        MakeOk(new SyntheticObservationMessage(1, 1, 1, [0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x00]), bootId: 1, seq: 2, ticks: 200),
        MakeOk(new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), bootId: 1, seq: 3, ticks: 300)
    ];

    private static WireParseResult MakeOk(WireMessage message, ulong bootId, ulong seq, ulong ticks)
    {
        WireMessageType msgType = message switch
        {
            HelloMessage => WireMessageType.Hello,
            SyntheticObservationMessage => WireMessageType.SyntheticObservation,
            DeviceStatusMessage => WireMessageType.DeviceStatus,
            ErrorMessage => WireMessageType.Error,
            _ => throw new InvalidOperationException($"Unsupported message type '{message.GetType().Name}'.")
        };

        return new WireParseResult(
            WireParseStatus.Ok,
            new WireFrameHeader(
                WireConstants.ProtocolMajor,
                WireConstants.ProtocolMinor,
                msgType,
                0,
                0,
                0,
                bootId,
                seq,
                ticks),
            message);
    }

    private static byte[] EncodeSingle(WireMessage message, ulong bootId, ulong seq, ulong ticks)
    {
        byte[] buf = new byte[WireConstants.MaxWireFrameBytes];
        WireParseStatus status = WireFrameCodec.EncodeMessage(message, bootId, seq, ticks, buf, out int len);
        Assert.That(status, Is.EqualTo(WireParseStatus.Ok));
        return buf[..len];
    }

    private static void WriteEncoded(Stream target, WireMessage message, ulong bootId, ulong seq, ulong ticks) =>
        target.Write(EncodeSingle(message, bootId, seq, ticks));

    private static string FindRepositoryRoot()
    {
        AssemblyMetadataAttribute? attr = typeof(GoldenVectorAndNativeInteropTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "OpenVehicleLab.RepositoryRoot", StringComparison.Ordinal));
        return Path.GetFullPath(attr?.Value ?? throw new InvalidOperationException("Missing RepositoryRoot metadata."));
    }

    private static string ResolveFreshNativeProducerPath()
    {
        string? envPath = Environment.GetEnvironmentVariable("OVL_NATIVE_PRODUCER_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            string fullEnvPath = Path.GetFullPath(envPath);
            Assert.That(File.Exists(fullEnvPath), Is.True, $"OVL_NATIVE_PRODUCER_PATH does not exist: '{fullEnvPath}'.");
            return fullEnvPath;
        }

        string repoRoot = FindRepositoryRoot();
        string exeName = OperatingSystem.IsWindows() ? "ovl_wire_fixture_producer.exe" : "ovl_wire_fixture_producer";
        string[] candidates =
        [
            Path.Combine(repoRoot, "firmware", "protocol", "build", exeName),
            Path.Combine(repoRoot, "firmware", "protocol", "build", "Release", exeName),
            Path.Combine(repoRoot, "firmware", "protocol", "build", "Debug", exeName)
        ];

        string? resolved = candidates.FirstOrDefault(File.Exists);
        Assert.That(
            resolved,
            Is.Not.Null,
            $"Compiled native C++ fixture producer not found. Run tools/build-native-fixtures.ps1 (see tests/README.md) or set OVL_NATIVE_PRODUCER_PATH.");

        // Guard against stale native binaries masking C++ source changes
        DateTime binaryUtc = File.GetLastWriteTimeUtc(resolved!);
        string[] watchedSources =
        [
            Path.Combine(repoRoot, "firmware", "protocol", "src", "wire_codec.cpp"),
            Path.Combine(repoRoot, "firmware", "protocol", "src", "cobs.cpp"),
            Path.Combine(repoRoot, "firmware", "protocol", "tests", "wire_fixture_producer.cpp")
        ];

        foreach (string src in watchedSources)
        {
            if (File.Exists(src))
            {
                DateTime srcUtc = File.GetLastWriteTimeUtc(src);
                Assert.That(
                    binaryUtc,
                    Is.GreaterThanOrEqualTo(srcUtc.AddSeconds(-2)),
                    $"Native binary '{resolved}' is older than source '{src}'. Rebuild firmware/protocol before running interop tests.");
            }
        }

        return resolved!;
    }

    private static async Task<string> ResolvePythonExecutableAsync(
        string? configuredOverride = null,
        string? searchPath = null,
        string? localBin = null)
    {
        string? configured = configuredOverride ?? Environment.GetEnvironmentVariable("OVL_PYTHON_EXECUTABLE");
        string executable = FindPythonExecutable(
            configured,
            searchPath ?? Environment.GetEnvironmentVariable("PATH"),
            localBin ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));

        BinaryProcessResult version;
        try
        {
            version = await BinaryProcessRunner.RunAsync(
                executable,
                ["--version"],
                maxStdoutBytes: 1024,
                maxStderrBytes: 1024,
                timeout: TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or TimeoutException)
        {
            throw new InvalidOperationException(
                $"Python executable failed bounded '--version' validation: '{executable}'.",
                ex);
        }

        string versionText = Encoding.UTF8.GetString(version.StandardOutput).Trim();
        if (version.ExitCode != 0 || !versionText.StartsWith("Python ", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Configured Python executable failed bounded '--version' validation (exit {version.ExitCode}): " +
                $"stdout='{versionText}', stderr='{version.StandardError}'.");
        }

        return executable;
    }

    private static string FindPythonExecutable(string? configured, string? path, string localBin)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(configured);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new InvalidOperationException("OVL_PYTHON_EXECUTABLE is not a valid executable path.", ex);
            }

            if (!File.Exists(fullPath) || IsWindowsStoreAlias(fullPath))
            {
                throw new InvalidOperationException(
                    $"OVL_PYTHON_EXECUTABLE does not identify a usable Python executable: '{fullPath}'.");
            }

            return fullPath;
        }

        string[] executableNames = OperatingSystem.IsWindows()
            ? ["python3.14.exe", "python3.13.exe", "python3.12.exe", "python3.11.exe", "python3.exe", "python.exe"]
            : ["python3.14", "python3.13", "python3.12", "python3.11", "python3", "python"];
        foreach (string directory in (path ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (string executableName in executableNames)
            {
                string candidate = Path.Combine(directory.Trim('"'), executableName);
                if (File.Exists(candidate) && !IsWindowsStoreAlias(candidate))
                {
                    return candidate;
                }
            }
        }

        foreach (string executableName in executableNames)
        {
            string localPython = Path.Combine(localBin, executableName);
            if (File.Exists(localPython) && !IsWindowsStoreAlias(localPython))
            {
                return localPython;
            }
        }

        throw new InvalidOperationException(
            "Could not locate Python. Install Python or set OVL_PYTHON_EXECUTABLE to its executable path.");
    }

    private static bool IsWindowsStoreAlias(string candidate) =>
        OperatingSystem.IsWindows()
        && Path.GetFullPath(candidate).Contains("\\Microsoft\\WindowsApps\\", StringComparison.OrdinalIgnoreCase);
}
