namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Explicit lifecycle state of a full-boot <c>OVL-WIRE-1</c> synthetic acquisition session.
/// </summary>
public enum WireSessionState
{
    /// <summary>Waiting for the initial <c>Hello</c> handshake frame establishing boot identity and clock metadata.</summary>
    AwaitingHello = 0,

    /// <summary>Handshake validated; actively receiving observations and non-terminal status frames for a single boot.</summary>
    Receiving = 1,

    /// <summary><c>DeviceStatus(TerminalComplete)</c> validated; awaiting clean underlying stream EOF with no trailing data.</summary>
    TerminalReceived = 2,

    /// <summary>Stream reached clean EOF after terminal verification with zero framing or session errors.</summary>
    Completed = 3,

    /// <summary>Session encountered a framing, protocol, sequence, boot, clock, cancellation, or transport violation and stopped.</summary>
    Faulted = 4,

    /// <summary>Consumer abandoned enumeration before reaching protocol completion and clean EOF.</summary>
    Abandoned = 5
}
