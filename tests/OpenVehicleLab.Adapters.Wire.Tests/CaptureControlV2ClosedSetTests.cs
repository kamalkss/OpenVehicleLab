using NUnit.Framework;
using OpenVehicleLab.Cli.Commands;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// The host may send only the closed OVL-CAPTURE-CONTROL-2 opcode set. Pins the set so that adding a raw-send,
/// transmit or arbitrary-payload opcode fails a test (SAFETY.md: no arbitrary raw CAN transmission).
/// </summary>
[TestFixture]
public sealed class CaptureControlV2ClosedSetTests
{
    private static readonly byte[] Magic = [0x4F, 0x56, 0x4C, 0x43, 0x02]; // "OVLC" + version 2

    [Test]
    public void EveryBuilderEmitsOnlyTheClosedOpcodeSet()
    {
        var opcodes = new HashSet<byte>
        {
            CaptureControlV2Request.CreateStartPassiveCan(500_000, 1)[5],
            CaptureControlV2Request.CreateStopCapture()[5],
            CaptureControlV2Request.CreateStatusPing()[5],
        };

        Assert.That(opcodes, Is.EquivalentTo(new byte[] { 0x02, 0x03, 0x04 }));
    }

    [Test]
    public void EveryFrameIsTwelveBytesWithTheFixedMagic()
    {
        byte[][] frames =
        [
            CaptureControlV2Request.CreateStartPassiveCan(125_000, 1),
            CaptureControlV2Request.CreateStartPassiveCan(1_000_000, 255),
            CaptureControlV2Request.CreateStopCapture(),
            CaptureControlV2Request.CreateStatusPing(),
        ];

        foreach (byte[] frame in frames)
        {
            Assert.That(frame, Has.Length.EqualTo(CaptureControlV2Request.FrameBytes));
            Assert.That(frame.AsSpan(0, Magic.Length).ToArray(), Is.EqualTo(Magic));
        }
    }

    [Test]
    public void StartRejectsBusIdZeroAndUnsupportedBitrates()
    {
        Assert.That(() => CaptureControlV2Request.CreateStartPassiveCan(500_000, 0), Throws.InstanceOf<ArgumentException>());
        Assert.That(() => CaptureControlV2Request.CreateStartPassiveCan(250_001, 1), Throws.InstanceOf<ArgumentException>());
    }
}
