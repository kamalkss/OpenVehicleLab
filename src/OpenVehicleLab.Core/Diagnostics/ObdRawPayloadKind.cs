namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Distinguishes complete raw OBD/UDS application bytes from explicitly recorded absent responses.</summary>
public enum ObdRawPayloadKind : byte
{
    CompleteApplicationPayload = 1,
    QueryNoResponse = 2,
    QueryTimeout = 3,
    QueryNotAttempted = 4,
}
