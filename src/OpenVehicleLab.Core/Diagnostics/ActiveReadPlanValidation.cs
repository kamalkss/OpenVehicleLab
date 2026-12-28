namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. Exactly one of <see cref="Plan"/> or <see cref="Refusal"/> is set.</summary>
internal sealed record ActiveReadPlanValidation(ActiveReadPlan? Plan, ActiveReadRefusal? Refusal)
{
    public static ActiveReadPlanValidation Accepted(ActiveReadPlan plan) => new(plan, null);

    public static ActiveReadPlanValidation Refused(ActiveReadRefusal refusal) => new(null, refusal);
}
