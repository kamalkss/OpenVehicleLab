namespace OpenVehicleLab.Core.Export;

/// <summary>One CSV file: every data frame of one clock. Files are separate because times of different clocks cannot be compared.</summary>
/// <param name="ResolutionTicks">Smallest step of the clock when known. Frames closer together than this share a time.</param>
/// <param name="TimesRoundedDown">True when a tick is not a whole number of microseconds.</param>
public sealed record SavvyCanExportFile(
    string FileName,
    int ClockSegmentId,
    string ClockKind,
    long TickFrequencyHz,
    long? ResolutionTicks,
    long FrameCount,
    bool TimesRoundedDown,
    string Sha256);
