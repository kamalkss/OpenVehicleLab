namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. What one reply is, after it has been fully decoded against the request it would answer.</summary>
internal enum ActiveReadReplyKind
{
    /// <summary>Wrong service or PID for the request: not an answer to it.</summary>
    Unrelated,

    /// <summary>Exact length, exact service and PID, decodable. The only kind that can be evidence.</summary>
    ValidPositive,

    /// <summary>A well-formed 7F service 78: the ECU is still working. Not an answer, not a failure.</summary>
    ResponsePending,

    /// <summary>A well-formed 3-byte negative response other than response pending.</summary>
    Negative,

    /// <summary>Shaped like an answer to the request but wrong in length or content.</summary>
    Malformed,

    /// <summary>Longer than one classic CAN single frame.</summary>
    MultiFrame,
}
