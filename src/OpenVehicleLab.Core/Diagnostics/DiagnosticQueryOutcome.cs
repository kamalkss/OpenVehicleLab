namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Explicit diagnostic query outcome preserving request-response correlation and failure distinctions.</summary>
public enum DiagnosticQueryOutcome : byte
{
    PositiveResponse = 0,
    NegativeResponse = 1,
    UnsupportedOperation = 2,
    NoResponse = 3,
    Timeout = 4,
    MalformedResponse = 5,
    UnrelatedResponse = 6,
    ResponsePending = 7,
    RequestNotAttempted = 8,
    UnverifiedApplicability = 9,
}
