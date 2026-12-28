namespace OpenVehicleLab.Desktop.Controls.Chrome;

/// <summary>What the window is doing with evidence, as the context strip names it.</summary>
internal enum SessionContextMode
{
    Replay,
    Simulator,
    RawCan,
    PhysicalLocked,
    DeskBench,
    LiveCar,
}
