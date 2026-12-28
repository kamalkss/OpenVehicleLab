using System.Buffers.Binary;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Interpretation;

internal sealed class SyntheticRawDecoder(
    string alias,
    string decoderVersion,
    string definitionVersion,
    long engineSpeedMultiplier,
    sbyte engineSpeedScaleExponent
) : ISyntheticDecoder
{
    public string ShortName { get; } = alias;
    public string DecoderId => "ovl.synthetic.decoder";
    public string DecoderVersion { get; } = decoderVersion;
    public string DefinitionId => SyntheticRawPayloadV1.FormatId;
    public string DefinitionVersion { get; } = definitionVersion;

    public InterpretedRecord Interpret(AssembledRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.Kind switch
        {
            RecordKind.RawBytes => DecodeRaw(record),
            RecordKind.SyntheticSample => PassthroughSample(record),
            RecordKind.QualityEvent => ProjectQuality(record),
            _ => Failure(record, null, "UnsupportedRecordKind"),
        };
    }

    private InterpretedRecord DecodeRaw(AssembledRecord record)
    {
        OwnedBytes? owned = record.RawPayload;
        if (owned is null)
        {
            return Failure(record, null, "MissingRawPayload");
        }

        if (
            !string.Equals(owned.FormatId, SyntheticRawPayloadV1.FormatId, StringComparison.Ordinal)
        )
        {
            return Failure(record, null, "UnsupportedFormatId");
        }

        ReadOnlySpan<byte> bytes = owned.AsSpan();
        if (bytes.Length != SyntheticRawPayloadV1.ByteLength)
        {
            return Failure(record, null, "InvalidPayloadLength");
        }

        if (bytes[5] != 0 || bytes[6] != 0 || bytes[7] != 0)
        {
            return Failure(record, null, "NonZeroReservedBytes");
        }

        ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(bytes[..2]);
        ushort rawValue = BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..4]);
        byte flags = bytes[4];
        if ((flags & ~SyntheticRawPayloadV1.FlagValidZero) != 0)
        {
            return Failure(record, null, "ReservedFlagBitsSet");
        }

        bool validZeroFlag = (flags & SyntheticRawPayloadV1.FlagValidZero) != 0;
        if (validZeroFlag && rawValue != 0)
        {
            return Failure(record, TagToSignalId(tag), "ContradictoryValidZeroFlag");
        }

        return tag switch
        {
            SyntheticRawPayloadV1.SignalTagEngineSpeed => new InterpretedRecord(
                record.AppendIndex,
                record.Timestamp,
                InterpretationEntryTag.DecodedRaw,
                "synthetic.engine_speed",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                new FixedPointValue(
                    checked(rawValue * engineSpeedMultiplier),
                    engineSpeedScaleExponent
                ),
                null,
                DecoderId,
                DecoderVersion,
                DefinitionId,
                DefinitionVersion
            ),
            SyntheticRawPayloadV1.SignalTagCoolant => new InterpretedRecord(
                record.AppendIndex,
                record.Timestamp,
                InterpretationEntryTag.DecodedRaw,
                "synthetic.coolant_temp",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "degC",
                new FixedPointValue(checked((long)rawValue - 400L), -1),
                null,
                DecoderId,
                DecoderVersion,
                DefinitionId,
                DefinitionVersion
            ),
            _ => Failure(record, null, "UnknownSignalTag"),
        };
    }

    private InterpretedRecord PassthroughSample(AssembledRecord record)
    {
        SampleMeasurement sample =
            record.Sample
            ?? throw new InvalidOperationException(
                $"SyntheticSample record at append index {record.AppendIndex} is missing SampleMeasurement."
            );
        return new InterpretedRecord(
            record.AppendIndex,
            record.Timestamp,
            InterpretationEntryTag.PassthroughSample,
            sample.SignalId,
            sample.Availability,
            sample.Validity,
            sample.Unit,
            sample.Value,
            null,
            DecoderId,
            DecoderVersion,
            DefinitionId,
            DefinitionVersion
        );
    }

    private InterpretedRecord ProjectQuality(AssembledRecord record)
    {
        Acquisition.QualityEvent q =
            record.Quality
            ?? throw new InvalidOperationException(
                $"QualityEvent record at append index {record.AppendIndex} is missing QualityEvent."
            );
        return new InterpretedRecord(
            record.AppendIndex,
            record.Timestamp,
            InterpretationEntryTag.QualityEventRef,
            null,
            CapabilityAvailability.NotApplicable,
            SampleValidity.Missing,
            null,
            null,
            $"{q.Kind}:{q.Stage}",
            DecoderId,
            DecoderVersion,
            DefinitionId,
            DefinitionVersion
        );
    }

    private InterpretedRecord Failure(AssembledRecord record, string? signalId, string reason) =>
        new(
            record.AppendIndex,
            record.Timestamp,
            InterpretationEntryTag.DecoderFailure,
            signalId,
            CapabilityAvailability.Unknown,
            SampleValidity.Invalid,
            null,
            null,
            reason,
            DecoderId,
            DecoderVersion,
            DefinitionId,
            DefinitionVersion
        );

    private static string? TagToSignalId(ushort tag) =>
        tag switch
        {
            SyntheticRawPayloadV1.SignalTagEngineSpeed => "synthetic.engine_speed",
            SyntheticRawPayloadV1.SignalTagCoolant => "synthetic.coolant_temp",
            _ => null,
        };
}
