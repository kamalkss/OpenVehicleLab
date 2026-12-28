using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Versioned immutable enhanced UDS/OEM diagnostic application-payload envelope (ovl.uds.raw.v1).
/// Supplements ovl.obd.raw.v1 with 8-bit sub-function and 16-bit DID/identifier request context without altering V1 binary contracts.
/// </summary>
public sealed record EnhancedDiagnosticRawEnvelopeV1
{
    public const string FormatId = "ovl.uds.raw.v1";
    public const byte CurrentVersion = 1;
    public const int MaxSourceEcuBytes = 128;
    public const int MaxTransportContextBytes = 256;
    public const int MaxApplicationPayloadBytes = 4095;

    private const int HeaderSize = 24;
    private static readonly byte[] MagicBytes = "OVLUDS1\0"u8.ToArray();
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public EnhancedDiagnosticRawEnvelopeV1(
        ObdRawPayloadKind payloadKind,
        ProvenanceVerification ecuVerification,
        string? sourceEcu,
        byte? requestedService,
        byte? requestedSubFunction,
        ushort? requestedIdentifier16,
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

        if (requestedSubFunction.HasValue && !requestedService.HasValue)
        {
            throw new ArgumentException("Requested sub-function requires a requested service.", nameof(requestedSubFunction));
        }

        if (requestedIdentifier16.HasValue && !requestedService.HasValue)
        {
            throw new ArgumentException("Requested 16-bit identifier requires a requested service.", nameof(requestedIdentifier16));
        }

        RequestedService = requestedService;
        RequestedSubFunction = requestedSubFunction;
        RequestedIdentifier16 = requestedIdentifier16;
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
    public byte? RequestedSubFunction { get; }
    public ushort? RequestedIdentifier16 { get; }
    public string? TransportContext { get; }
    public ImmutableArray<byte> ApplicationPayload { get; }

    public OwnedBytes Encode()
    {
        byte[] ecuBytes = SourceEcu is null ? [] : StrictUtf8.GetBytes(SourceEcu);
        byte[] contextBytes = TransportContext is null ? [] : StrictUtf8.GetBytes(TransportContext);
        byte flags = 0;
        if (RequestedService.HasValue) flags |= 0x01;
        if (RequestedSubFunction.HasValue) flags |= 0x02;
        if (RequestedIdentifier16.HasValue) flags |= 0x04;
        if (TransportContext is not null) flags |= 0x08;

        int totalSize = checked(HeaderSize + ecuBytes.Length + contextBytes.Length + ApplicationPayload.Length);
        byte[] buffer = new byte[totalSize];
        MagicBytes.CopyTo(buffer, 0);
        buffer[8] = CurrentVersion;
        buffer[9] = (byte)PayloadKind;
        buffer[10] = (byte)EcuVerification;
        buffer[11] = flags;
        buffer[12] = RequestedService ?? 0;
        buffer[13] = RequestedSubFunction ?? 0;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(14, 2), RequestedIdentifier16 ?? 0);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(16, 2), (ushort)ecuBytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(18, 2), (ushort)contextBytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(20, 2), (ushort)ApplicationPayload.Length);
        buffer[22] = 0; // reserved
        buffer[23] = 0; // reserved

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
        out EnhancedDiagnosticRawEnvelopeV1? envelope,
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
        out EnhancedDiagnosticRawEnvelopeV1? envelope,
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
            error = "Invalid ovl.uds.raw.v1 magic bytes.";
            return false;
        }

        if (bytes[8] != CurrentVersion)
        {
            error = $"Unsupported enhanced envelope version {bytes[8]}.";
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
            error = $"Unsupported envelope flag bits 0x{flags:X2}.";
            return false;
        }

        byte? requestedService = (flags & 0x01) != 0 ? bytes[12] : null;
        byte? requestedSubFunction = (flags & 0x02) != 0 ? bytes[13] : null;
        ushort? requestedIdentifier16 = (flags & 0x04) != 0 ? BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(14, 2)) : null;
        bool hasContext = (flags & 0x08) != 0;

        if (!requestedService.HasValue && (requestedSubFunction.HasValue || requestedIdentifier16.HasValue))
        {
            error = "Envelope flags indicate sub-function or 16-bit identifier without requested service.";
            return false;
        }

        int ecuLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(16, 2));
        int contextLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(18, 2));
        int payloadLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(20, 2));

        if (ecuLen > MaxSourceEcuBytes || contextLen > MaxTransportContextBytes || payloadLen > MaxApplicationPayloadBytes)
        {
            error = "Envelope field length exceeds ovl.uds.raw.v1 bounds.";
            return false;
        }

        if (!hasContext && contextLen > 0)
        {
            error = "Envelope transport-context bytes present without context flag.";
            return false;
        }

        if (bytes[22] != 0 || bytes[23] != 0)
        {
            error = "Envelope reserved bytes must be zero.";
            return false;
        }

        int expectedTotal = HeaderSize + ecuLen + contextLen + payloadLen;
        if (bytes.Length != expectedTotal)
        {
            error = $"Envelope length {bytes.Length} does not match expected {expectedTotal} bytes.";
            return false;
        }

        int offset = HeaderSize;
        string? sourceEcu = null;
        if (ecuLen > 0)
        {
            try
            {
                sourceEcu = StrictUtf8.GetString(bytes.Slice(offset, ecuLen));
            }
            catch (DecoderFallbackException)
            {
                error = "Source ECU contains invalid UTF-8 bytes.";
                return false;
            }
        }

        offset += ecuLen;
        string? transportContext = null;
        if (hasContext)
        {
            try
            {
                transportContext = StrictUtf8.GetString(bytes.Slice(offset, contextLen));
            }
            catch (DecoderFallbackException)
            {
                error = "Transport context contains invalid UTF-8 bytes.";
                return false;
            }
        }

        offset += contextLen;
        ImmutableArray<byte> payload = [.. bytes.Slice(offset, payloadLen)];
        if (payloadKind != ObdRawPayloadKind.CompleteApplicationPayload && payload.Length > 0)
        {
            error = "Absent-response payload kinds must carry an empty application payload.";
            return false;
        }

        envelope = new EnhancedDiagnosticRawEnvelopeV1(
            payloadKind,
            ecuVerification,
            sourceEcu,
            requestedService,
            requestedSubFunction,
            requestedIdentifier16,
            transportContext,
            payload);
        error = null;
        return true;
    }
}
