namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. A validated single-operation plan: one operation, one named target, one finite deadline and the
/// expected reply metadata. Only <see cref="ActiveReadPlanValidator"/> produces plans used by the reader.
/// </summary>
internal sealed record ActiveReadPlan(
    ActiveReadOperation Operation,
    ResponderId Target,
    TimeSpan Deadline,
    ExpectedActiveReadResponse Expected);
