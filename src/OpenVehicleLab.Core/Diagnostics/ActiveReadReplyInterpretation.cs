namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. Result of fully decoding one reply. <see cref="Measurement"/> is set when the decoder ran;
/// the bitmap fields are set only for a valid support bitmap.
/// </summary>
internal sealed record ActiveReadReplyInterpretation(
    ActiveReadReplyKind Kind,
    string Reason,
    DecodedDiagnosticMeasurement? Measurement = null,
    byte BitmapService = 0,
    byte BitmapRangeBase = 0,
    uint? BitmapMask = null);
