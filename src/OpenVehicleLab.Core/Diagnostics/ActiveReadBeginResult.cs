namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. Exactly one of <see cref="Exchange"/> or <see cref="Refusal"/> is set.</summary>
internal sealed record ActiveReadBeginResult(ActiveReadExchange? Exchange, ActiveReadRefusal? Refusal);
