namespace OpenVehicleLab.Adapters.Wire;

public enum EnhancedReadStatus
{
    Answered,
    Refused,
    NoAnswer,

    /// <summary>The module or the question was set aside earlier in this session, so nothing was sent.</summary>
    NotAsked,
}
