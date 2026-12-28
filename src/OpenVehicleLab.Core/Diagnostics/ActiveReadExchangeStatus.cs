namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. Terminal states are distinct; only <see cref="PositiveResponse"/> can carry a value.</summary>
internal enum ActiveReadExchangeStatus
{
    Pending,
    PositiveResponse,
    NegativeResponse,
    Timeout,
    MalformedResponse,
    MultiFrameRefused,
    Ambiguous,
}
