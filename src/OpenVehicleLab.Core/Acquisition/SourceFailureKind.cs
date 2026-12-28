namespace OpenVehicleLab.Core.Acquisition;

/// <summary>
/// Machine-readable acquisition failure classification carried by <see cref="SourceAcquisitionException"/>.
/// Kept distinct from human-readable diagnostic messages so Core never parses exception text.
/// </summary>
public enum SourceFailureKind
{
    SourceFault = 0,
    TransportInterruption = 1,
    MissingTerminal = 2,
    UnknownTail = 3,
    ReportedLoss = 4,
    UnexpectedReset = 5,
    ParserRejection = 6
}
