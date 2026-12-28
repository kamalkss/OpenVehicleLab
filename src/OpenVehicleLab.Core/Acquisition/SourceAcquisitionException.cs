using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Acquisition;

/// <summary>
/// Structured acquisition failure carrying machine-readable failure classification and unknown-tail /
/// unknown-loss semantics from an <see cref="IObservationSource"/> to <see cref="Recording.RecordingCoordinator"/>
/// without coupling Core to concrete protocol or adapter assemblies.
/// </summary>
public sealed class SourceAcquisitionException : Exception
{
    public SourceAcquisitionException(
        SourceFailureKind failureKind,
        string message,
        bool hasUnknownTail = false,
        bool hasUnknownLoss = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        FailureKind = DomainValidation.ValidateDefinedEnum(failureKind, nameof(failureKind));
        HasUnknownTail = hasUnknownTail || failureKind is SourceFailureKind.MissingTerminal
            or SourceFailureKind.UnknownTail
            or SourceFailureKind.TransportInterruption
            or SourceFailureKind.UnexpectedReset;
        HasUnknownLoss = hasUnknownLoss || HasUnknownTail || failureKind == SourceFailureKind.ParserRejection;
    }

    public SourceFailureKind FailureKind { get; }
    public bool HasUnknownTail { get; }
    public bool HasUnknownLoss { get; }

    internal void ApplyCompletenessReasons(ISet<string> reasons)
    {
        reasons.Add("SourceFault");
        if (HasUnknownTail)
        {
            reasons.Add("UnknownTail");
        }

        if (HasUnknownLoss && !HasUnknownTail)
        {
            reasons.Add("UnknownSourceLoss");
        }
    }
}
