namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>How far one module of a fault scan has come.</summary>
internal enum MultiModuleScanStatus
{
    Waiting,
    Scanning,
    Answered,
    NoAnswer,

    /// <summary>The module refused with 0x33: the car's security gateway or the module itself does not allow this read.</summary>
    SecurityGateway,

    /// <summary>The module answered 0x11: it does not have the request.</summary>
    NotSupported,

    /// <summary>It has neither UDS 19 nor the older KWP 18.</summary>
    NeitherSupported,
    Refused,
}
