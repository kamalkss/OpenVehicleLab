using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// Test-only helper for building valid and faulted <c>OVL-WIRE-1</c> binary byte streams.
/// </summary>
internal sealed class WireTestStreamBuilder
{
    private readonly List<byte> _buffer = [];

    public static byte[] SampleRpmRaw => [0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x00];
    public static byte[] SampleCoolantRaw => [0x02, 0x00, 0xE2, 0x04, 0x00, 0x00, 0x00, 0x00];

    public WireTestStreamBuilder AddHello(
        ulong bootId = 0x0102030405060708UL,
        ulong transportSeq = 1,
        ulong deviceTicks = 100,
        ulong tickFrequencyHz = 1_000_000,
        ulong resolutionTicks = 1,
        ushort capabilityFlags = 1,
        byte originTag = WireConstants.OriginSynthetic)
    {
        return AddMessage(
            new HelloMessage(tickFrequencyHz, resolutionTicks, capabilityFlags, originTag),
            bootId,
            transportSeq,
            deviceTicks);
    }

    public WireTestStreamBuilder AddObservation(
        ulong observationSeq,
        ushort channelId,
        byte[] rawPayload,
        ulong bootId = 0x0102030405060708UL,
        ulong transportSeq = 2,
        ulong deviceTicks = 1000)
    {
        return AddMessage(
            new SyntheticObservationMessage(observationSeq, channelId, WireConstants.FormatSyntheticRawV1, [.. rawPayload]),
            bootId,
            transportSeq,
            deviceTicks);
    }

    public WireTestStreamBuilder AddDeviceStatus(
        ulong emittedObservations,
        ulong droppedObservations,
        uint queueHighWatermark,
        WireDeviceState deviceState,
        ulong bootId = 0x0102030405060708UL,
        ulong transportSeq = 4,
        ulong deviceTicks = 3000)
    {
        return AddMessage(
            new DeviceStatusMessage(emittedObservations, droppedObservations, queueHighWatermark, deviceState),
            bootId,
            transportSeq,
            deviceTicks);
    }

    public WireTestStreamBuilder AddError(
        ushort errorCode,
        ushort detailCode,
        ulong bootId = 0x0102030405060708UL,
        ulong transportSeq = 3,
        ulong deviceTicks = 2500)
    {
        return AddMessage(
            new ErrorMessage(errorCode, detailCode),
            bootId,
            transportSeq,
            deviceTicks);
    }

    public WireTestStreamBuilder AddCorruptedCrcFrame(
        ulong bootId = 0x0102030405060708UL,
        ulong transportSeq = 3,
        ulong deviceTicks = 2500)
    {
        byte[] encoded = Encode(new ErrorMessage(1, 1), bootId, transportSeq, deviceTicks);
        encoded[^2] ^= 0x01;
        _buffer.AddRange(encoded);
        return this;
    }

    public WireTestStreamBuilder AddRawBytes(ReadOnlySpan<byte> bytes)
    {
        _buffer.AddRange(bytes);
        return this;
    }

    public WireTestStreamBuilder AddMessage(
        WireMessage message,
        ulong bootId,
        ulong transportSeq,
        ulong deviceTicks)
    {
        _buffer.AddRange(Encode(message, bootId, transportSeq, deviceTicks));
        return this;
    }

    public byte[] ToArray() => [.. _buffer];

    private static byte[] Encode(WireMessage message, ulong bootId, ulong transportSeq, ulong deviceTicks)
    {
        byte[] buf = new byte[WireConstants.MaxWireFrameBytes];
        WireParseStatus status = WireFrameCodec.EncodeMessage(message, bootId, transportSeq, deviceTicks, buf, out int len);
        if (status != WireParseStatus.Ok)
        {
            throw new InvalidOperationException($"Test builder failed to encode {message.GetType().Name}: {status}.");
        }

        return buf[..len];
    }
}
