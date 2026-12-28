using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>Nothing was opened, or what was opened is closed again. <see cref="Reason"/> lets a screen offer the right next step.</summary>
public sealed class OpenRefusedException(OpenDenialReason reason, string message) : UnauthorizedAccessException(message)
{
    public OpenDenialReason Reason { get; } = reason;
}
