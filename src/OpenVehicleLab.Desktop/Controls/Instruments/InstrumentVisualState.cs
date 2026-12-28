namespace OpenVehicleLab.Desktop.Controls.Instruments;

/// <summary>How trustworthy a displayed reading is. Each state has its own glyph, caption and treatment.</summary>
internal enum InstrumentVisualState
{
    Valid,
    Stale,
    Missing,
    Timeout,
    Error,
    Unsupported,
    Undecoded,
}
