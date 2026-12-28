namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. Scripted misbehaviour of one synthetic ECU for one PID.</summary>
internal enum SyntheticEcuFault
{
    /// <summary>No reply at all.</summary>
    Silent,

    /// <summary>Negative reply 7F 01 22 (conditions not correct).</summary>
    NegativeConditionsNotCorrect,

    /// <summary>Positive reply even though the ECU's own bitmap declares the PID unsupported.</summary>
    PositiveDespiteBitmap,

    /// <summary>Positive reply longer than one classic CAN single frame can carry.</summary>
    MultiFrameReply,

    /// <summary>Positive reply missing its last data byte.</summary>
    TruncatedReply,
}
