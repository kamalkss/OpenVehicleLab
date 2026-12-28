namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>A recording that was left out, with the first reason that applied.</summary>
public sealed record ExcludedBaselineSession(string SessionId, ExcludedSessionReason Reason, string Detail);
