namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Whether a committed raw record could be read as an <c>ovl.can.raw.v1</c> envelope.</summary>
public enum CanFrameValidity : byte
{
    /// <summary>The envelope decoded and passed its own validation.</summary>
    Valid = 1,

    /// <summary>The record claims <c>ovl.can.raw.v1</c> but its bytes failed envelope validation. The bytes stay in the evidence.</summary>
    InvalidEnvelope = 2,

    /// <summary>The record carries a different <c>ovl.can.raw.*</c> format that this projection does not understand.</summary>
    UnsupportedFormat = 3,
}
