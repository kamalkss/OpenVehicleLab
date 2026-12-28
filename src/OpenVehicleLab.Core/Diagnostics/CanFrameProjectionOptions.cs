namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Resource bounds for a raw CAN projection. Counts stay exact when a bound is reached; only retained detail is capped.</summary>
public sealed record CanFrameProjectionOptions
{
    public const int DefaultMaxRetainedRows = 10_000;
    public const int DefaultMaxKeys = 512;
    public const int DefaultMaxEvidenceIndices = 1_024;

    /// <summary>Most frame rows kept for paged detail. Further rows are counted in <c>RowsNotRetained</c>.</summary>
    public int MaxRetainedRows { get; init; } = DefaultMaxRetainedRows;

    /// <summary>Frame rows skipped before retention starts, to look at a later part of a long recording.</summary>
    public long FirstRetainedRow { get; init; }

    /// <summary>
    /// Retains the block of <see cref="MaxRetainedRows"/> frame rows that holds this append index, instead of
    /// starting at <see cref="FirstRetainedRow"/>. Blocks start at multiples of the block size.
    /// </summary>
    public long? SeekAppendIndex { get; init; }

    /// <summary>Most distinct frame keys summarised. Frames of further keys are counted in <c>KeyOverflowFrameCount</c>.</summary>
    public int MaxKeys { get; init; } = DefaultMaxKeys;

    /// <summary>Most skipped evidence-record append indices listed. The count itself stays exact.</summary>
    public int MaxEvidenceIndices { get; init; } = DefaultMaxEvidenceIndices;

    /// <summary>Most decoded sequence observations kept for replay/preview. Counts in the summary stay exact.</summary>
    public int MaxSequenceObservations { get; init; } = DefaultMaxRetainedRows;

    /// <summary>Enables the fixture-only bench sequence decoder when the session provenance is synthetic.</summary>
    public bool EnableBenchSequenceDecoder { get; init; } = true;

    /// <summary>Optional explicit fixture context override. Non-synthetic session provenance is never promoted to synthetic.</summary>
    public CanSequenceFixtureContext? SequenceContext { get; init; }
}
