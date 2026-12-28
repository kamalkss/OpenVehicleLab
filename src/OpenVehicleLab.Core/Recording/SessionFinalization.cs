using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

/// <summary>
/// Immutable terminal finalization request submitted to <see cref="ISessionWriter"/>.
/// Snapshots <see cref="CompletenessReasons"/> on construction so caller mutation cannot alter
/// a queued finalization request.
/// </summary>
public sealed record SessionFinalization
{
    public SessionFinalization(
        RuntimeSessionState TerminalState,
        OperationalOutcome OperationalOutcome,
        CompletenessStatus Completeness,
        IReadOnlyList<string> CompletenessReasons)
    {
        ArgumentNullException.ThrowIfNull(CompletenessReasons);
        ImmutableArray<string> snapshot = ImmutableArray.CreateRange(CompletenessReasons);
        foreach (string reason in snapshot)
        {
            if (reason is null)
            {
                throw new ArgumentException("CompletenessReasons must not contain null entries.", nameof(CompletenessReasons));
            }
        }

        this.TerminalState = TerminalState;
        this.OperationalOutcome = OperationalOutcome;
        this.Completeness = Completeness;
        this.CompletenessReasons = snapshot;
    }

    public RuntimeSessionState TerminalState { get; }
    public OperationalOutcome OperationalOutcome { get; }
    public CompletenessStatus Completeness { get; }
    public IReadOnlyList<string> CompletenessReasons { get; }
}
