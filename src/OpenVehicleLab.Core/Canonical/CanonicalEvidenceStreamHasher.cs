using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Canonical;

internal sealed class CanonicalEvidenceStreamHasher : IDisposable
{
    private readonly EvidenceSnapshotHeader _header;
    private readonly IncrementalHash _hasher;
    private readonly CanonicalSink _sink;
    private readonly Dictionary<int, long> _registeredSegments;
    private readonly string[] _sortedReasons;
    private long _expectedAppend = 1;
    private long _writtenRecords;
    private bool _completed;
    private bool _disposed;

    public CanonicalEvidenceStreamHasher(EvidenceSnapshotHeader header, Stream? destination = null)
    {
        ArgumentNullException.ThrowIfNull(header);
        ValidateHeader(header, out _registeredSegments, out _sortedReasons);
        _header = header;
        _hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        _sink = new CanonicalSink(_hasher, destination);
        // 1. Header
        _sink.WriteRaw(CanonicalEvidenceEncoder.HeaderMagic);
        _sink.WriteLpUtf8(header.SchemaVersion);
        _sink.WriteU8(
            (byte)
                DomainValidation.ValidateDefinedEnum(
                    header.Provenance.Origin,
                    nameof(header.Provenance.Origin)
                )
        );
        _sink.WriteU8(
            (byte)
                DomainValidation.ValidateDefinedEnum(
                    header.Provenance.AcquisitionMethod,
                    nameof(header.Provenance.AcquisitionMethod)
                )
        );
        _sink.WriteU8(
            (byte)
                DomainValidation.ValidateDefinedEnum(
                    header.Provenance.Verification,
                    nameof(header.Provenance.Verification)
                )
        );
        _sink.WriteLpUtf8(header.Provenance.SourceId);
        _sink.WriteLpUtf8(header.Provenance.SourceVersion);
        _sink.WriteOptionalLpUtf8(header.Provenance.GeneratorId);
        _sink.WriteOptionalLpUtf8(header.Provenance.GeneratorVersion);
        _sink.WriteOptionalLpUtf8(header.Provenance.ScenarioId);
        _sink.WriteOptionalLpUtf8(header.Provenance.ScenarioVersion);
        _sink.WriteOptionalLpUtf8(header.Provenance.ScenarioContentHash);
        _sink.WriteOptionalU64(header.Provenance.Seed);
        // 2. Clock segments (ascending SegmentId)
        RegisteredClockSegment[] orderedSegments =
        [
            .. header.ClockSegments.OrderBy(s => s.Segment.SegmentId),
        ];
        _sink.WriteU32(checked((uint)orderedSegments.Length));
        foreach (RegisteredClockSegment reg in orderedSegments)
        {
            _sink.WriteI32(reg.Segment.SegmentId);
            _sink.WriteLpUtf8(reg.Segment.SourceId);
            _sink.WriteLpUtf8(reg.Segment.ClockKind);
            _sink.WriteI64(reg.Segment.TickFrequencyHz);
            _sink.WriteOptionalLpUtf8(reg.Segment.BootId);
            _sink.WriteOptionalI64(reg.Segment.ResolutionTicks);
            _sink.WriteOptionalI64(reg.Segment.MappingUncertaintyNs);
            _sink.WriteI64(reg.StartedAtAppend);
        }

        // 3. Declared record count (verified against actual written count on Complete)
        _sink.WriteU64(checked((ulong)header.CommitCursor));
    }

    public void WriteRecord(AssembledRecord record)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            throw new InvalidOperationException("Canonical stream has already been completed.");
        }

        ArgumentNullException.ThrowIfNull(record);
        if (record.AppendIndex != _expectedAppend)
        {
            throw new InvalidOperationException(
                $"Expected contiguous append index {_expectedAppend}, found {record.AppendIndex}."
            );
        }

        if (_writtenRecords >= _header.CommitCursor)
        {
            throw new InvalidOperationException(
                $"Record count exceeded declared CommitCursor ({_header.CommitCursor})."
            );
        }

        ValidateRecord(record, _header.Completeness, _registeredSegments);
        _expectedAppend = checked(_expectedAppend + 1);
        _writtenRecords = checked(_writtenRecords + 1);
        _sink.WriteI64(record.AppendIndex);
        _sink.WriteU8((byte)DomainValidation.ValidateDefinedEnum(record.Kind, nameof(record.Kind)));
        _sink.WriteI32(record.Timestamp.SegmentId);
        _sink.WriteI64(record.Timestamp.Ticks);
        _sink.WriteOptionalLpUtf8(record.Channel);
        _sink.WriteOptionalI64(record.SourceSequence);
        switch (record.Kind)
        {
            case RecordKind.SyntheticSample:
                SampleMeasurement sample = record.Sample!;
                _sink.WriteLpUtf8(sample.SignalId);
                _sink.WriteU8((byte)sample.Availability);
                _sink.WriteU8((byte)sample.Validity);
                _sink.WriteOptionalLpUtf8(sample.Unit);
                if (sample.Value.HasValue)
                {
                    _sink.WriteU8(0x01);
                    _sink.WriteI64(sample.Value.Value.Mantissa);
                    _sink.WriteI8(sample.Value.Value.ScaleExponent);
                }
                else
                {
                    _sink.WriteU8(0x00);
                }

                break;
            case RecordKind.RawBytes:
            case RecordKind.EvidenceRecord:
                OwnedBytes raw = record.RawPayload!;
                _sink.WriteLpUtf8(raw.FormatId);
                _sink.WriteLpBytes(raw.AsSpan());
                break;
            case RecordKind.QualityEvent:
                Acquisition.QualityEvent quality = record.Quality!;
                _sink.WriteU8((byte)quality.Kind);
                _sink.WriteLpUtf8(quality.Stage);
                _sink.WriteOptionalI64(quality.KnownCount);
                _sink.WriteOptionalI64(quality.SequenceStart);
                _sink.WriteOptionalI64(quality.SequenceEnd);
                break;
            default:
                throw new InvalidOperationException($"Unsupported record kind '{record.Kind}'.");
        }
    }

    public string Complete(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_completed)
        {
            throw new InvalidOperationException("Canonical stream has already been completed.");
        }

        if (_writtenRecords != _header.CommitCursor)
        {
            throw new InvalidOperationException(
                $"Streamed record count ({_writtenRecords}) does not match declared CommitCursor ({_header.CommitCursor})."
            );
        }

        _completed = true;
        // 4. Terminal scope marker
        _sink.WriteRaw(CanonicalEvidenceEncoder.TerminalMagic);
        _sink.WriteI64(_header.CommitCursor);
        _sink.WriteU8(
            (byte)
                DomainValidation.ValidateDefinedEnum(
                    _header.OperationalOutcome,
                    nameof(_header.OperationalOutcome)
                )
        );
        _sink.WriteU8(
            (byte)
                DomainValidation.ValidateDefinedEnum(
                    _header.Completeness,
                    nameof(_header.Completeness)
                )
        );
        _sink.WriteU32(checked((uint)_sortedReasons.Length));
        foreach (string reason in _sortedReasons)
        {
            _sink.WriteLpUtf8(reason);
        }

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        _hasher.GetHashAndReset(hash);
        return CanonicalEvidenceEncoder.DigestPrefix + Convert.ToHexStringLower(hash);
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _hasher.Dispose();
        }
    }

    private static void ValidateHeader(
        EvidenceSnapshotHeader header,
        out Dictionary<int, long> registeredSegments,
        out string[] sortedReasons
    )
    {
        if (header.Provenance is null)
        {
            throw new ArgumentException("Session Provenance must not be null.", nameof(header));
        }

        if (!string.Equals(header.SchemaVersion, "1.0", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Unsupported evidence schema version '{header.SchemaVersion}'. Supported version: '1.0'."
            );
        }

        if (
            !string.Equals(
                header.CanonicalVersion,
                CanonicalEvidenceEncoder.FormatVersion,
                StringComparison.Ordinal
            )
        )
        {
            throw new InvalidOperationException(
                $"Unsupported canonical version '{header.CanonicalVersion}'. Supported version: '{CanonicalEvidenceEncoder.FormatVersion}'."
            );
        }

        if (header.ClockSegments.IsDefault)
        {
            throw new ArgumentException(
                "Session ClockSegments array must not be default.",
                nameof(header)
            );
        }

        if (header.CompletenessReasons.IsDefault)
        {
            throw new ArgumentException(
                "Session CompletenessReasons array must not be default.",
                nameof(header)
            );
        }

        if (header.CommitCursor < 0)
        {
            throw new InvalidOperationException(
                $"CommitCursor must not be negative ({header.CommitCursor})."
            );
        }

        if (header.CompletenessReasons.Length > EvidenceLimits.MaxCompletenessReasons)
        {
            throw new InvalidOperationException(
                $"CompletenessReasons count ({header.CompletenessReasons.Length}) exceeds limit ({EvidenceLimits.MaxCompletenessReasons})."
            );
        }

        var seenReasons = new HashSet<string>(StringComparer.Ordinal);
        foreach (string reason in header.CompletenessReasons)
        {
            DomainValidation.ValidateIdentifier(reason, nameof(header.CompletenessReasons));
            if (!seenReasons.Add(reason))
            {
                throw new InvalidOperationException($"Duplicate completeness reason '{reason}'.");
            }
        }

        if (
            header.RuntimeState
            is not (
                Recording.RuntimeSessionState.Finalized
                or Recording.RuntimeSessionState.Faulted
            )
        )
        {
            throw new InvalidOperationException(
                $"Cannot canonically encode non-terminal session in runtime state '{header.RuntimeState}'."
            );
        }

        if (
            !Recording.SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                header.RuntimeState,
                header.OperationalOutcome,
                header.Completeness,
                header.CompletenessReasons,
                hasPersistedLossEvent: false,
                out string? lifecycleViolation
            )
        )
        {
            throw new InvalidOperationException(lifecycleViolation);
        }

        registeredSegments = new Dictionary<int, long>();
        foreach (RegisteredClockSegment reg in header.ClockSegments)
        {
            if (reg is null || reg.Segment is null)
            {
                throw new ArgumentException(
                    "ClockSegments must not contain null entries.",
                    nameof(header)
                );
            }

            if (reg.StartedAtAppend < 0 || reg.StartedAtAppend > header.CommitCursor)
            {
                throw new InvalidOperationException(
                    $"ClockSegment {reg.Segment.SegmentId} has out-of-range StartedAtAppend ({reg.StartedAtAppend})."
                );
            }

            if (!registeredSegments.TryAdd(reg.Segment.SegmentId, reg.StartedAtAppend))
            {
                throw new InvalidOperationException(
                    $"Duplicate ClockSegment ID {reg.Segment.SegmentId} in session."
                );
            }
        }

        sortedReasons = [.. header.CompletenessReasons.OrderBy(r => r, StringComparer.Ordinal)];
    }

    private static void ValidateRecord(
        AssembledRecord record,
        CompletenessStatus completeness,
        Dictionary<int, long> registeredSegments
    )
    {
        DomainValidation.ValidateDefinedEnum(record.Kind, nameof(record.Kind));
        if (!record.Timestamp.IsInitialized)
        {
            throw new InvalidOperationException(
                $"Record at append index {record.AppendIndex} has an uninitialized ClockTimestamp."
            );
        }

        if (!registeredSegments.TryGetValue(record.Timestamp.SegmentId, out long startedAtAppend))
        {
            throw new InvalidOperationException(
                $"Record at append index {record.AppendIndex} references unregistered clock segment {record.Timestamp.SegmentId}."
            );
        }

        if (record.AppendIndex <= startedAtAppend)
        {
            throw new InvalidOperationException(
                $"Record at append index {record.AppendIndex} references clock segment {record.Timestamp.SegmentId} before its registration boundary ({startedAtAppend})."
            );
        }

        switch (record.Kind)
        {
            case RecordKind.SyntheticSample:
                if (
                    record.Sample is null
                    || record.RawPayload is not null
                    || record.Quality is not null
                )
                {
                    throw new InvalidOperationException(
                        $"SyntheticSample record at append index {record.AppendIndex} must carry only SampleMeasurement."
                    );
                }

                break;
            case RecordKind.RawBytes:
            case RecordKind.EvidenceRecord:
                if (
                    record.RawPayload is null
                    || record.Sample is not null
                    || record.Quality is not null
                )
                {
                    throw new InvalidOperationException(
                        $"RawBytes record at append index {record.AppendIndex} must carry only OwnedBytes."
                    );
                }

                break;
            case RecordKind.QualityEvent:
                if (
                    record.Quality is null
                    || record.Sample is not null
                    || record.RawPayload is not null
                )
                {
                    throw new InvalidOperationException(
                        $"QualityEvent record at append index {record.AppendIndex} must carry only QualityEvent."
                    );
                }

                if (
                    record.Quality.Timestamp != record.Timestamp
                    || !string.Equals(
                        record.Quality.Channel,
                        record.Channel,
                        StringComparison.Ordinal
                    )
                    || record.Quality.SourceSequence != record.SourceSequence
                )
                {
                    throw new InvalidOperationException(
                        $"QualityEvent envelope at append index {record.AppendIndex} does not match QualityEvent payload metadata."
                    );
                }

                if (
                    completeness == CompletenessStatus.Complete
                    && Recording.SessionIntegrityRules.IsLossQualityKind(record.Quality.Kind)
                )
                {
                    throw new InvalidOperationException(
                        $"Complete session cannot contain loss quality event '{record.Quality.Kind}' at append index {record.AppendIndex}."
                    );
                }

                break;
            default:
                throw new InvalidOperationException($"Unsupported record kind '{record.Kind}'.");
        }
    }
}
