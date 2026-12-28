namespace OpenVehicleLab.Core.Diagnostics.HealthCheck;

/// <summary>What one recording shows of one module. There is no status for "good".</summary>
public enum SystemHealthStatus
{
    FaultsPresent,
    BorderlineOrFindings,
    NoFaultsObserved,
    DroppedOut,
    NotAsked,
}
