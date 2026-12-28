namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. One issued request and its outcome. Times are on the injected virtual clock.
/// <see cref="Measurement"/> holds a value only for a valid positive reply; failures keep their reason and raw context.
/// </summary>
internal sealed record ActiveReadExchange(
    long Sequence,
    ActiveReadPlan Plan,
    TimeSpan StartedElapsed,
    TimeSpan DeadlineElapsed,
    ActiveReadExchangeStatus Status,
    TimeSpan? CompletedElapsed,
    DecodedDiagnosticMeasurement? Measurement,
    uint? SupportBitmap,
    string? FailureReason,
    int ResponsePendingCount = 0,
    long Epoch = 1);
