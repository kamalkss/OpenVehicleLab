using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Core.Replay;

/// <summary>
/// Deterministic, bounded, single-pass read-only replay engine operating over a consistent terminal snapshot.
/// Never mutates evidence, never invokes physical adapters, and never retains all records in memory.
/// </summary>
public static class ReplayEngine
{
    public static async Task<ReplaySummary> ReplayAsync(
        ICommittedEvidenceReader reader,
        ISyntheticDecoder? decoder = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(reader);
        EvidenceSnapshotHeader header = reader.Header;
        using var evidenceHasher = new CanonicalEvidenceStreamHasher(header);
        using CanonicalInterpretationStreamHasher? interpHasher = decoder is not null
            ? new CanonicalInterpretationStreamHasher(decoder, header.CommitCursor)
            : null;
        long obsCount = 0;
        long qualCount = 0;
        long knownLost = 0;
        bool hasUnknownLoss = header.CompletenessReasons.Contains(
            "UnknownSourceLoss",
            StringComparer.Ordinal
        );
        bool hasUnknownTail = header.CompletenessReasons.Contains(
            "UnknownTail",
            StringComparer.Ordinal
        );
        bool hasLossEvent = false;
        long interpretedCount = 0;
        long failedInterpretationCount = 0;
        await foreach (
            AssembledRecord record in reader
                .ReadRecordsAsync(cancellationToken)
                .ConfigureAwait(false)
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            evidenceHasher.WriteRecord(record);
            switch (record.Kind)
            {
                case RecordKind.SyntheticSample:
                case RecordKind.RawBytes:
                    obsCount = checked(obsCount + 1);
                    break;
                case RecordKind.QualityEvent:
                    qualCount = checked(qualCount + 1);
                    if (record.Quality is not null)
                    {
                        SessionIntegrityRules.AccumulateQualityLoss(
                            record.Quality,
                            ref knownLost,
                            ref hasUnknownLoss,
                            ref hasLossEvent
                        );
                    }

                    break;
            }

            if (decoder is not null && interpHasher is not null)
            {
                InterpretedRecord interpreted = decoder.Interpret(record);
                interpHasher.WriteEntry(interpreted);
                interpretedCount = checked(interpretedCount + 1);
                if (interpreted.EntryTag == InterpretationEntryTag.DecoderFailure)
                {
                    failedInterpretationCount = checked(failedInterpretationCount + 1);
                }
            }
        }

        string evidenceDigest = evidenceHasher.Complete(cancellationToken);
        string? interpretationDigest = interpHasher?.Complete(evidenceDigest, cancellationToken);
        return new ReplaySummary(
            header.SessionId,
            header.Provenance.Origin,
            header.Provenance.AcquisitionMethod,
            header.SchemaVersion,
            header.CanonicalVersion,
            header.RuntimeState,
            header.OperationalOutcome,
            header.Completeness,
            header.CompletenessReasons,
            header.CommitCursor,
            header.ClockSegments.Length,
            obsCount,
            qualCount,
            knownLost,
            hasUnknownLoss || hasUnknownTail,
            hasUnknownTail,
            evidenceDigest,
            decoder?.DecoderId,
            decoder?.DecoderVersion,
            decoder?.DefinitionId,
            decoder?.DefinitionVersion,
            interpretationDigest,
            interpretedCount,
            failedInterpretationCount
        );
    }
}
