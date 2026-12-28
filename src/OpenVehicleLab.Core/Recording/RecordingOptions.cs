using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public sealed record RecordingOptions
{
    public const int DefaultQueueCapacity = 2_048;
    public const long DefaultMaxQueuedAndInFlightBytes = 8L * 1024 * 1024;
    public const int DefaultMaxIndividualPayloadBytes = EvidenceLimits.MaxRawPayloadBytes;
    public const long MetadataOverheadBytes = 128;
    public const int DefaultBatchRecordLimit = 256;
    public const long DefaultBatchByteLimit = 1L * 1024 * 1024;
    public static readonly TimeSpan DefaultMaxBatchAge = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan DefaultCleanupDeadline = TimeSpan.FromSeconds(10);
    public const long DefaultLogicalStorageQuotaBytes = 256L * 1024 * 1024;
    public int QueueCapacity { get; init; } = DefaultQueueCapacity;
    public long MaxQueuedAndInFlightBytes { get; init; } = DefaultMaxQueuedAndInFlightBytes;
    public int MaxIndividualPayloadBytes { get; init; } = DefaultMaxIndividualPayloadBytes;
    public int BatchRecordLimit { get; init; } = DefaultBatchRecordLimit;
    public long BatchByteLimit { get; init; } = DefaultBatchByteLimit;
    public TimeSpan MaxBatchAge { get; init; } = DefaultMaxBatchAge;
    public TimeSpan CleanupDeadline { get; init; } = DefaultCleanupDeadline;
    public long LogicalStorageQuotaBytes { get; init; } = DefaultLogicalStorageQuotaBytes;
    public static RecordingOptions Default { get; } = new();

    /// <summary>
    /// For a full CAN bus (CAR-27). Every commit waits for the disk, so the default of 256 records per commit limits a
    /// slow disk to little more than a full bus delivers. Larger commits only happen when records are waiting. All
    /// other limits, and waiting for the disk itself, stay as they are.
    /// </summary>
    public static RecordingOptions ForCarBroadcasts { get; } = new() { QueueCapacity = 8_192, BatchRecordLimit = 2_048 };

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(QueueCapacity, 0, nameof(QueueCapacity));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            MaxQueuedAndInFlightBytes,
            0,
            nameof(MaxQueuedAndInFlightBytes)
        );
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            MaxIndividualPayloadBytes,
            0,
            nameof(MaxIndividualPayloadBytes)
        );
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            MaxIndividualPayloadBytes,
            EvidenceLimits.MaxRawPayloadBytes,
            nameof(MaxIndividualPayloadBytes)
        );
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            BatchRecordLimit,
            0,
            nameof(BatchRecordLimit)
        );
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            BatchByteLimit,
            0,
            nameof(BatchByteLimit)
        );
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            MaxBatchAge,
            TimeSpan.Zero,
            nameof(MaxBatchAge)
        );
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            CleanupDeadline,
            TimeSpan.Zero,
            nameof(CleanupDeadline)
        );
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            LogicalStorageQuotaBytes,
            0,
            nameof(LogicalStorageQuotaBytes)
        );
        long minRequiredBudget = checked((long)MaxIndividualPayloadBytes + MetadataOverheadBytes);
        if (minRequiredBudget > MaxQueuedAndInFlightBytes)
        {
            throw new ArgumentException(
                $"MaxIndividualPayloadBytes + MetadataOverheadBytes ({minRequiredBudget}) must not exceed MaxQueuedAndInFlightBytes ({MaxQueuedAndInFlightBytes})."
            );
        }

        if (minRequiredBudget > BatchByteLimit)
        {
            throw new ArgumentException(
                $"MaxIndividualPayloadBytes + MetadataOverheadBytes ({minRequiredBudget}) must not exceed BatchByteLimit ({BatchByteLimit})."
            );
        }
    }
}
