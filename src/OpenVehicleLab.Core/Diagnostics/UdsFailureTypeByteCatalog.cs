namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Common SAE J2012-DA failure type bytes, the third byte of a UDS fault code. The wording has not been checked against
/// the SAE document itself. A byte that is not listed has no description: it is shown as its number.
/// </summary>
public static class UdsFailureTypeByteCatalog
{
    public static string? Describe(byte failureType) => failureType switch
    {
        0x00 => "No subtype",
        0x01 => "General electrical failure",
        0x02 => "General signal failure",
        0x04 => "System internal failure",
        0x07 => "Mechanical failure",
        0x11 => "Circuit short to ground",
        0x12 => "Circuit short to battery",
        0x13 => "Circuit open",
        0x14 => "Circuit short to ground or open",
        0x15 => "Circuit short to battery or open",
        0x16 => "Circuit voltage below threshold",
        0x17 => "Circuit voltage above threshold",
        0x18 => "Circuit current below threshold",
        0x19 => "Circuit current above threshold",
        0x1C => "Circuit voltage out of range",
        0x1D => "Circuit current out of range",
        0x1F => "Circuit intermittent",
        0x23 => "Signal stuck low",
        0x24 => "Signal stuck high",
        0x29 => "Signal invalid",
        0x2F => "Signal erratic",
        0x31 => "No signal",
        0x62 => "Signal compare failure",
        0x64 => "Signal plausibility failure",
        0x71 => "Actuator stuck",
        0x72 => "Actuator stuck open",
        0x73 => "Actuator stuck closed",
        0x87 => "Missing message",
        0x92 => "Performance or incorrect operation",
        0x96 => "Component internal failure",
        _ => null,
    };
}
