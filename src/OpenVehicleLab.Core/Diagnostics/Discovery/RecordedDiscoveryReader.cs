using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Diagnostics.Discovery;

/// <summary>Reads the inputs of the signal finders from a saved recording. It asks a car for nothing.</summary>
public static class RecordedDiscoveryReader
{
    public const int MaxFrames = 500_000;

    public static async Task<RecordedDiscoveryInputs> ReadAsync(
        Func<CancellationToken, ValueTask<ICommittedEvidenceReader>> open, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(open);
        DiagnosticInvestigationReport report;
        await using (ICommittedEvidenceReader reader = await open(cancellationToken).ConfigureAwait(false))
        {
            report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        await using ICommittedEvidenceReader second = await open(cancellationToken).ConfigureAwait(false);
        (ImmutableArray<CanSignalFrame> frames, bool cut) = await FramesAsync(second, cancellationToken).ConfigureAwait(false);
        return new RecordedDiscoveryInputs(report, frames, Responses(report), cut);
    }

    private static async Task<(ImmutableArray<CanSignalFrame> Frames, bool Cut)> FramesAsync(
        ICommittedEvidenceReader reader, CancellationToken cancellationToken)
    {
        var frames = ImmutableArray.CreateBuilder<CanSignalFrame>();
        await foreach (AssembledRecord record in reader.ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (record.RawPayload is not { FormatId: CanRawEnvelopeV1.FormatId } raw || Decode(raw) is not { } frame
                || frame.IsErrorFrame || frame.IsRemoteRequest)
            {
                continue;
            }

            if (frames.Count == MaxFrames)
            {
                return (frames.ToImmutable(), true);
            }

            frames.Add(new(frame.CanId, frame.IsExtended, record.Timestamp.SegmentId, record.Timestamp.Ticks, frame.Data));
        }

        return (frames.ToImmutable(), false);
    }

    private static CanRawEnvelopeV1? Decode(Evidence.OwnedBytes raw)
    {
        try
        {
            return CanRawEnvelopeV1.Decode(raw);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The data of positive "61 id" and "62 id id" replies. The vehicle number is never among them.</summary>
    private static ImmutableArray<ObservedResponse> Responses(DiagnosticInvestigationReport report)
    {
        var responses = ImmutableArray.CreateBuilder<ObservedResponse>();
        foreach (DiagnosticResponseEnvelope envelope in report.ObservedRawResponses)
        {
            if (envelope is not { SourceEcu: { } module, EvidenceReference: { ClockSegmentId: { } segment, TimestampTicks: { } ticks } }
                || envelope.RawHex.Length % 2 != 0 || !envelope.RawHex.All(char.IsAsciiHexDigit))
            {
                continue;
            }

            byte[] reply = Convert.FromHexString(envelope.RawHex);
            if (reply.Length > 2 && reply[0] == 0x61)
            {
                responses.Add(new(module, 0x21, reply[1], segment, ticks, [.. reply.AsSpan(2)]));
            }
            else if (reply.Length > 3 && reply[0] == 0x62)
            {
                ushort identifier = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(1, 2));
                if (!EnhancedReadGuard.IsVehicleNumber(identifier))
                {
                    responses.Add(new(module, 0x22, identifier, segment, ticks, [.. reply.AsSpan(3)]));
                }
            }
        }

        return responses.ToImmutable();
    }
}
