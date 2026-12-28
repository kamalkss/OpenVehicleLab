using System.Security.Cryptography;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Interpretation;

/// <summary>
/// Normative OVL-INTERP-1 canonical binary encoder and single-pass incremental SHA-256 interpretation digester.
/// Reuses OVL-CANON-1 primitive encodings (big-endian integers, strict UTF-8, explicit presence/enum tags).
/// Binds the interpretation digest to the exact OVL-CANON-1 evidence digest in its terminal trailer so both
/// digests can be computed in a single O(1)-memory streaming pass over committed evidence.
/// </summary>
public sealed class CanonicalInterpretationStreamHasher : IDisposable
{
    public const string FormatVersion = "OVL-INTERP-1";
    public const string DigestPrefix = "ovl-interp-1:sha256:";
    private static ReadOnlySpan<byte> HeaderMagic => "OVL-INTERP-1\n"u8;
    private static ReadOnlySpan<byte> TerminalMagic => "END-OVL-INTERP-1\n"u8;

    private readonly ISyntheticDecoder _decoder;
    private readonly long _expectedSourceRecordCount;
    private readonly IncrementalHash _hasher;
    private readonly CanonicalSink _sink;
    private long _writtenEntries;
    private bool _completed;
    private bool _disposed;

    public CanonicalInterpretationStreamHasher(
        ISyntheticDecoder decoder,
        long expectedSourceRecordCount,
        Stream? destination = null
    )
    {
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedSourceRecordCount);
        _decoder = decoder;
        _expectedSourceRecordCount = expectedSourceRecordCount;
        _hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        _sink = new CanonicalSink(_hasher, destination);
        // 1. Header
        _sink.WriteRaw(HeaderMagic);
        _sink.WriteLpUtf8(
            DomainValidation.ValidateIdentifier(decoder.DecoderId, nameof(decoder.DecoderId))
        );
        _sink.WriteLpUtf8(
            DomainValidation.ValidateIdentifier(
                decoder.DecoderVersion,
                nameof(decoder.DecoderVersion)
            )
        );
        _sink.WriteLpUtf8(
            DomainValidation.ValidateIdentifier(decoder.DefinitionId, nameof(decoder.DefinitionId))
        );
        _sink.WriteLpUtf8(
            DomainValidation.ValidateIdentifier(
                decoder.DefinitionVersion,
                nameof(decoder.DefinitionVersion)
            )
        );
        _sink.WriteU64(checked((ulong)expectedSourceRecordCount));
    }

    public void WriteEntry(InterpretedRecord entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            throw new InvalidOperationException(
                "Interpretation stream has already been completed."
            );
        }

        ArgumentNullException.ThrowIfNull(entry);
        long expectedAppend = checked(_writtenEntries + 1);
        if (entry.AppendIndex != expectedAppend)
        {
            throw new InvalidOperationException(
                $"Interpretation entries must be contiguous by AppendIndex (expected={expectedAppend}, current={entry.AppendIndex})."
            );
        }

        if (
            !string.Equals(entry.DecoderId, _decoder.DecoderId, StringComparison.Ordinal)
            || !string.Equals(
                entry.DecoderVersion,
                _decoder.DecoderVersion,
                StringComparison.Ordinal
            )
        )
        {
            throw new InvalidOperationException(
                "InterpretedRecord decoder metadata does not match stream decoder."
            );
        }

        _writtenEntries = checked(_writtenEntries + 1);
        _sink.WriteU8(
            (byte)DomainValidation.ValidateDefinedEnum(entry.EntryTag, nameof(entry.EntryTag))
        );
        _sink.WriteI64(entry.AppendIndex);
        _sink.WriteI32(entry.Timestamp.SegmentId);
        _sink.WriteI64(entry.Timestamp.Ticks);
        _sink.WriteOptionalLpUtf8(entry.SignalId);
        _sink.WriteU8(
            (byte)
                DomainValidation.ValidateDefinedEnum(entry.Availability, nameof(entry.Availability))
        );
        _sink.WriteU8(
            (byte)DomainValidation.ValidateDefinedEnum(entry.Validity, nameof(entry.Validity))
        );
        _sink.WriteOptionalLpUtf8(entry.Unit);
        if (entry.Value.HasValue)
        {
            _sink.WriteU8(0x01);
            _sink.WriteI64(entry.Value.Value.Mantissa);
            _sink.WriteI8(entry.Value.Value.ScaleExponent);
        }
        else
        {
            _sink.WriteU8(0x00);
        }

        _sink.WriteOptionalLpUtf8(entry.FailureReason);
    }

    public string Complete(string evidenceDigest, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_completed)
        {
            throw new InvalidOperationException(
                "Interpretation stream has already been completed."
            );
        }

        if (!CanonicalEvidenceEncoder.IsValidEvidenceDigest(evidenceDigest))
        {
            throw new ArgumentException(
                $"Invalid OVL-CANON-1 evidence digest '{evidenceDigest}'. Expected '{CanonicalEvidenceEncoder.DigestPrefix}<64-lowercase-hex>'.",
                nameof(evidenceDigest)
            );
        }

        if (_writtenEntries != _expectedSourceRecordCount)
        {
            throw new InvalidOperationException(
                $"Written interpretation entry count ({_writtenEntries}) does not match expected source record count ({_expectedSourceRecordCount})."
            );
        }

        _completed = true;
        // 2. Terminal trailer binding the interpretation digest to the exact evidence digest
        _sink.WriteRaw(TerminalMagic);
        _sink.WriteLpUtf8(evidenceDigest);
        _sink.WriteU64(checked((ulong)_writtenEntries));
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        _hasher.GetHashAndReset(hash);
        return DigestPrefix + Convert.ToHexStringLower(hash);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _hasher.Dispose();
        }
    }
}
