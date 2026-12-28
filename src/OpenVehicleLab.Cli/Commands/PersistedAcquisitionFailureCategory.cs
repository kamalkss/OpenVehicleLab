namespace OpenVehicleLab.Cli.Commands;

internal enum PersistedAcquisitionFailureCategory
{
    None = 0,
    PersistenceMismatch = 1,
    ProvenanceMismatch = 2,
    ClockMismatch = 3,
    PayloadMismatch = 4,
    InterpretationMismatch = 5,
    ReplayMismatch = 6,
}
