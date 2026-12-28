namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Explicit outcome of parsing one buffered ELM/STN command-response exchange.</summary>
public enum ElmResponseStatus
{
    Ok = 0,
    NoData = 1,
    UnableToConnect = 2,
    BusInitError = 3,
    CanError = 4,
    Stopped = 5,
    UnknownCommand = 6,
    Timeout = 7,
    Malformed = 8,
    ProtocolError = 9,
    /// <summary>Valid responder data was decoded, but the adapter also reported an error token (R-F10).</summary>
    PartialWithAdapterError = 10,
    /// <summary>The adapter restarted or warned about power, so its setup can no longer be trusted (CAR-43).</summary>
    AdapterReset = 11,
}
