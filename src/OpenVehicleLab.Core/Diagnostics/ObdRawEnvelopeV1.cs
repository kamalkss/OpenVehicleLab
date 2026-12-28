using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Versioned immutable raw diagnostic application-payload envelope stored inside OwnedBytes (ovl.obd.raw.v1).
/// Keeps request context, ECU identity/verification, and raw application bytes separate from CAN transport timing.
/// </summary>
public sealed record ObdRawEnvelopeV1
{
    public const string FormatId = "ovl.obd.raw.v1";
    public const byte CurrentVersion = 1;
    public const int MaxSourceEcuBytes = 128;
    public const int MaxTransportContextBytes = 256;
    public const int MaxApplicationPayloadBytes = 4095;

    private const int HeaderSize = 22;
    private static readonly byte[] MagicBytes = "OVLOBD1\0"u8.ToArray();
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public ObdRawEnvelopeV1(
        ObdRawPayloadKind payloadKind,
        ProvenanceVerification ecuVerification,
        string? sourceEcu,
        byte? requestedService,
        byte? requestedParameter,
        byte? requestedFrame,
        string? transportContext,
        ImmutableArray<byte> applicationPayload)
    {
        PayloadKind = DomainValidation.ValidateDefinedEnum(payloadKind, nameof(payloadKind));
        EcuVerification = DomainValidation.ValidateDefinedEnum(ecuVerification, nameof(ecuVerification));
        SourceEcu = DomainValidation.ValidateOptionalText(sourceEcu, nameof(sourceEcu));
        if (SourceEcu is not null && StrictUtf8.GetByteCount(SourceEcu) > MaxSourceEcuBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceEcu), $"Source ECU exceeds {MaxSourceEcuBytes} UTF-8 bytes.");
        }

        if (requestedParameter.HasValue && !requestedService.HasValue)
        {
            throw new ArgumentException("Requested parameter requires a requested service.", nameof(requestedParameter));
        }

        if (requestedFrame.HasValue && !requestedService.HasValue)
        {
            throw new ArgumentException("Requested frame requires a requested service.", nameof(requestedFrame));
        }

        RequestedService = requestedService;
        RequestedParameter = requestedParameter;
        RequestedFrame = requestedFrame;
        TransportContext = DomainValidation.ValidateOptionalText(transportContext, nameof(transportContext));
        if (TransportContext is not null && StrictUtf8.GetByteCount(TransportContext) > MaxTransportContextBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(transportContext), $"Transport context exceeds {MaxTransportContextBytes} UTF-8 bytes.");
        }

        if (applicationPayload.IsDefault)
        {
            throw new ArgumentException("Application payload must not be default.", nameof(applicationPayload));
        }

        if (applicationPayload.Length > MaxApplicationPayloadBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(applicationPayload), $"Application payload exceeds {MaxApplicationPayloadBytes} bytes.");
        }

        if (payloadKind != ObdRawPayloadKind.CompleteApplicationPayload && applicationPayload.Length > 0)
        {
            throw new ArgumentException("Absent-response payload kinds must carry an empty application payload.", nameof(applicationPayload));
        }

        ApplicationPayload = applicationPayload;
    }

    public ObdRawPayloadKind PayloadKind { get; }
    public ProvenanceVerification EcuVerification { get; }
    public string? SourceEcu { get; }
    public byte? RequestedService { get; }
    public byte? RequestedParameter { get; }
    public byte? RequestedFrame { get; }
    public string? TransportContext { get; }
    public ImmutableArray<byte> ApplicationPayload { get; }

    public OwnedBytes Encode()
    {
        byte[] ecuBytes = SourceEcu is null ? [] : StrictUtf8.GetBytes(SourceEcu);
        byte[] contextBytes = TransportContext is null ? [] : StrictUtf8.GetBytes(TransportContext);
        byte flags = 0;
        if (RequestedService.HasValue) flags |= 0x01;
        if (RequestedParameter.HasValue) flags |= 0x02;
        if (RequestedFrame.HasValue) flags |= 0x04;
        if (TransportContext is not null) flags |= 0x08;

        int totalSize = checked(HeaderSize + ecuBytes.Length + contextBytes.Length + ApplicationPayload.Length);
        byte[] buffer = new byte[totalSize];
        MagicBytes.CopyTo(buffer, 0);
        buffer[8] = CurrentVersion;
        buffer[9] = (byte)PayloadKind;
        buffer[10] = (byte)EcuVerification;
        buffer[11] = flags;
        buffer[12] = RequestedService ?? 0;
        buffer[13] = RequestedParameter ?? 0;
        buffer[14] = RequestedFrame ?? 0;
        buffer[15] = 0; // reserved
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(16, 2), (ushort)ecuBytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(18, 2), (ushort)contextBytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(20, 2), (ushort)ApplicationPayload.Length);

        int offset = HeaderSize;
        ecuBytes.CopyTo(buffer, offset);
        offset += ecuBytes.Length;
        contextBytes.CopyTo(buffer, offset);
        offset += contextBytes.Length;
        ApplicationPayload.AsSpan().CopyTo(buffer.AsSpan(offset));

        return OwnedBytes.CopyFrom(FormatId, buffer);
    }

    public static bool TryDecode(
        OwnedBytes ownedBytes,
        out ObdRawEnvelopeV1? envelope,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(ownedBytes);
        if (!string.Equals(ownedBytes.FormatId, FormatId, StringComparison.Ordinal))
        {
            envelope = null;
            error = $"Unexpected payload format '{ownedBytes.FormatId}'; expected '{FormatId}'.";
            return false;
        }

        return TryDecode(ownedBytes.AsSpan(), out envelope, out error);
    }

    public static bool TryDecode(
        ReadOnlySpan<byte> bytes,
        out ObdRawEnvelopeV1? envelope,
        out string? error)
    {
        envelope = null;
        if (bytes.Length < HeaderSize)
        {
            error = $"Envelope shorter than {HeaderSize}-byte header ({bytes.Length} byte(s)).";
            return false;
        }

        if (!bytes[..8].SequenceEqual(MagicBytes))
        {
            error = "Invalid ovl.obd.raw.v1 magic bytes.";
            return false;
        }

        if (bytes[8] != CurrentVersion)
        {
            error = $"Unsupported envelope version {bytes[8]}.";
            return false;
        }

        ObdRawPayloadKind payloadKind = (ObdRawPayloadKind)bytes[9];
        if (!Enum.IsDefined(payloadKind))
        {
            error = $"Invalid payload kind {bytes[9]}.";
            return false;
        }

        ProvenanceVerification ecuVerification = (ProvenanceVerification)bytes[10];
        if (!Enum.IsDefined(ecuVerification))
        {
            error = $"Invalid ECU verification {bytes[10]}.";
            return false;
        }

        byte flags = bytes[11];
        if ((flags & 0xF0) != 0)
        {
            error = $"Envelope has unsupported flag bits 0x{flags:X2}.";
            return false;
        }

        if (bytes[15] != 0)
        {
            error = $"Envelope reserved byte must be 0, got 0x{bytes[15]:X2}.";
            return false;
        }

        bool hasReqService = (flags & 0x01) != 0;
        bool hasReqParam = (flags & 0x02) != 0;
        bool hasReqFrame = (flags & 0x04) != 0;
        bool hasContext = (flags & 0x08) != 0;

        if ((!hasReqService && bytes[12] != 0) || (!hasReqParam && bytes[13] != 0) || (!hasReqFrame && bytes[14] != 0))
        {
            error = "Envelope carries non-zero request bytes when corresponding presence flags are clear.";
            return false;
        }

        if ((hasReqParam || hasReqFrame) && !hasReqService)
        {
            error = "Envelope sets requested parameter/frame flag without requested service flag.";
            return false;
        }

        int ecuLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(16, 2));
        int contextLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(18, 2));
        int payloadLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(20, 2));

        if (ecuLen > MaxSourceEcuBytes || contextLen > MaxTransportContextBytes || payloadLen > MaxApplicationPayloadBytes)
        {
            error = "Envelope field length exceeds ovl.obd.raw.v1 bounds.";
            return false;
        }

        if (!hasContext && contextLen != 0)
        {
            error = "Envelope transport context length is non-zero without presence flag.";
            return false;
        }

        int expectedTotal = checked(HeaderSize + ecuLen + contextLen + payloadLen);
        if (bytes.Length != expectedTotal)
        {
            error = $"Envelope total length {bytes.Length} does not match expected {expectedTotal} bytes.";
            return false;
        }

        if (payloadKind != ObdRawPayloadKind.CompleteApplicationPayload && payloadLen != 0)
        {
            error = "Absent-response payload kind must have zero application payload bytes.";
            return false;
        }

        try
        {
            int offset = HeaderSize;
            string? sourceEcu = ecuLen == 0 ? null : StrictUtf8.GetString(bytes.Slice(offset, ecuLen));
            offset += ecuLen;
            string? transportContext = contextLen == 0 ? null : StrictUtf8.GetString(bytes.Slice(offset, contextLen));
            offset += contextLen;

            byte[] payloadCopy = payloadLen == 0 ? [] : bytes.Slice(offset, payloadLen).ToArray();
            ImmutableArray<byte> payload = ImmutableCollectionsMarshal.AsImmutableArray(payloadCopy);

            envelope = new ObdRawEnvelopeV1(
                payloadKind,
                ecuVerification,
                sourceEcu,
                hasReqService ? bytes[12] : null,
                hasReqParam ? bytes[13] : null,
                hasReqFrame ? bytes[14] : null,
                transportContext,
                payload);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or DecoderFallbackException)
        {
            envelope = null;
            error = ex.Message;
            return false;
        }
    }
}
