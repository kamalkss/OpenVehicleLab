using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>Decodes the raw CAN frames of a finished recording. It only reads: the recording stays the evidence.</summary>
public static class DbcBroadcastDecoder
{
    /// <summary>
    /// Yields every defined signal of every matching frame, in recording order, each with the clock and ticks of its frame.
    /// A frame whose length or identifier type does not fit its definition yields samples marked invalid, without a value.
    /// The caller keeps ownership of <paramref name="reader"/>.
    /// </summary>
    /// <param name="tally">Counts what was decoded and what was not. Complete only after the last sample was read.</param>
    public static IAsyncEnumerable<DecodedBroadcastSample> DecodeAsync(
        ICommittedEvidenceReader reader,
        DbcDatabase database,
        BroadcastDecodeTally? tally = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(database);
        return DecodeCoreAsync(reader, database, tally ?? new BroadcastDecodeTally(), cancellationToken);
    }

    private static async IAsyncEnumerable<DecodedBroadcastSample> DecodeCoreAsync(
        ICommittedEvidenceReader reader,
        DbcDatabase database,
        BroadcastDecodeTally tally,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (AssembledRecord record in reader.ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (record.Quality is { Kind: QualityKind.KnownGap or QualityKind.UnknownGap or QualityKind.QueueOverflow })
            {
                tally.GapRecords++;
                continue;
            }

            if (record.Kind != RecordKind.RawBytes
                || record.RawPayload?.FormatId is not (CanRawEnvelopeV1.FormatId or CanFdRawEnvelopeV1.FormatId))
            {
                tally.OtherRecords++;
                continue;
            }

            Frame frame;
            try
            {
                frame = Frame.Read(record.RawPayload);
            }
            catch (InvalidDataException)
            {
                tally.UnreadableRecords++;
                continue;
            }

            if (frame.HasNoData)
            {
                tally.FramesWithoutData++;
                continue;
            }

            // A definition for the same number with the other identifier type is a mismatch to show, not an unknown frame.
            DbcMessage? message = database.Find(frame.CanId, frame.IsExtended) ?? database.Find(frame.CanId, !frame.IsExtended);
            if (message is null)
            {
                tally.UnknownFrames++;
                continue;
            }

            bool fits = frame.IsExtended == message.IsExtended && frame.CanId == message.CanId && frame.Data.Length >= message.Dlc;
            if (fits)
            {
                tally.DecodedFrames++;
            }
            else
            {
                tally.MismatchedFrames++;
            }

            foreach (DbcSignal signal in message.Signals)
            {
                if (!DbcBitExtractor.IsPresent(fits, frame.Data.AsSpan(), message, signal))
                {
                    continue;
                }

                DbcSignalReading reading = DbcBitExtractor.Read(fits, frame.Data.AsSpan(), message, signal);
                yield return new DecodedBroadcastSample(
                    record.AppendIndex,
                    record.Timestamp.SegmentId,
                    record.Timestamp.Ticks,
                    frame.BusId,
                    frame.CanId,
                    frame.IsExtended,
                    signal.Name,
                    reading.RawInteger,
                    reading.PhysicalValue,
                    reading.EnumLabel,
                    signal.Unit,
                    reading.Validity,
                    reading.OutOfDeclaredRange,
                    signal.EvidenceLevel);
            }
        }
    }

    /// <summary>What decoding needs from either raw frame format.</summary>
    private readonly record struct Frame(int BusId, uint CanId, bool IsExtended, bool HasNoData, ImmutableArray<byte> Data)
    {
        public static Frame Read(OwnedBytes payload)
        {
            if (payload.FormatId == CanFdRawEnvelopeV1.FormatId)
            {
                CanFdRawEnvelopeV1 fd = CanFdRawEnvelopeV1.Decode(payload);
                return new Frame(fd.BusId, fd.CanId, fd.IsExtended, fd.IsErrorFrame, fd.Data);
            }

            CanRawEnvelopeV1 classic = CanRawEnvelopeV1.Decode(payload);
            return new Frame(classic.BusId, classic.CanId, classic.IsExtended, classic.IsRemoteRequest || classic.IsErrorFrame, classic.Data);
        }
    }
}
