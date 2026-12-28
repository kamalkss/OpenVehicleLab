namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. What a matching reply must look like: response service (request service | 0x40), the same
/// parameter, the named target responder and a fixed data length taken from a verified definition.
/// </summary>
internal sealed record ExpectedActiveReadResponse(
    byte ResponseService,
    byte Parameter,
    ResponderId Responder,
    int DataLength,
    bool IsSupportBitmap)
{
    /// <summary>Application payload length: response service byte, parameter byte, data bytes.</summary>
    public int ApplicationLength => 2 + DataLength;
}
