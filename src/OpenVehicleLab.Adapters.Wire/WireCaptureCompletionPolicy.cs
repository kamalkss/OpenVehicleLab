namespace OpenVehicleLab.Adapters.Wire;

/// <summary>Defines whether a wire source ends at stream EOF or at a verified logical capture boundary.</summary>
public enum WireCaptureCompletionPolicy
{
    /// <summary>Require TerminalComplete followed by clean physical stream EOF.</summary>
    RequireEndOfStream = 0,

    /// <summary>Complete at TerminalComplete after validating all bytes already returned by the current read.</summary>
    TerminalMessage = 1,
}
