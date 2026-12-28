namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. A refusal with its reason, a human-readable detail and the operation's source reference.</summary>
internal sealed record ActiveReadRefusal(
    ActiveReadRefusalReason Reason,
    string Detail,
    ActiveReadOperation Operation,
    ResponderId Target);
