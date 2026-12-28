namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Identifies the evidence origin and hardware posture of an acquisition monitor surface.
/// </summary>
public enum AcquisitionSourceKind
{
    /// <summary>Scripted synthetic ELM/STN simulator stream (Gate G0 offline software only).</summary>
    SyntheticSimulator = 0,

    /// <summary>Structured offline file import pipeline.</summary>
    FileImport = 1,

    /// <summary>Committed offline SQLite session replay.</summary>
    OfflineReplay = 2,

    /// <summary>Future physical vehicle/adapter port (locked until physical safety gates G1–G5 pass).</summary>
    FuturePhysicalLocked = 3,

    /// <summary>Car reader asking the invented car on the desk. Real hardware, but never vehicle evidence.</summary>
    BenchPretendCar = 4,

    /// <summary>Car reader asking a real, parked car (Gate G3).</summary>
    LiveCar = 5,
}
