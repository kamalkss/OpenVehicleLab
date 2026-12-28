namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Bounded sample slice window for inspecting later sections of large imported/sample recordings
/// while keeping the full SQLite recording and OVL-CANON-1 EvidenceDigest unchanged.
/// </summary>
public sealed record DiagnosticReplayWindow
{
    public DiagnosticReplayWindow(int sampleOffset = 0, int maxSamples = DiagnosticSessionReplay.MaxImportedMeasurements)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sampleOffset);
        if (maxSamples < 1 || maxSamples > DiagnosticSessionReplay.MaxImportedMeasurements)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxSamples),
                maxSamples,
                $"Analysis window maxSamples must be in [1, {DiagnosticSessionReplay.MaxImportedMeasurements}].");
        }

        SampleOffset = sampleOffset;
        MaxSamples = maxSamples;
    }

    public static DiagnosticReplayWindow Default { get; } = new(0, DiagnosticSessionReplay.MaxImportedMeasurements);

    public int SampleOffset { get; }
    public int MaxSamples { get; }
}
