namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. What happened to one received reply. Only <see cref="Attached"/> and <see cref="MultiFrameRefused"/> complete an exchange.</summary>
internal enum ActiveReadReplyDisposition
{
    Attached,
    WrongResponder,
    UnknownResponder,
    Unrelated,
    LateAfterTimeout,
    Unsolicited,
    MultiFrameRefused,
    DuplicateFromTarget,
    ResponsePending,
    AmbiguousAfterTimeout,
    DuplicateFromResponder,
    DroppedAtCapacity,
}
