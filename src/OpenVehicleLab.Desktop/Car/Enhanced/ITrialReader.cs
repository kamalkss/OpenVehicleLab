using System.Collections.Immutable;
using OpenVehicleLab.Adapters.Wire;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>An open link for one dual-anchor trial.</summary>
internal interface ITrialReader : IEnhancedLink
{
    /// <returns>The candidate's outcome, then the anchor's.</returns>
    Task<ImmutableArray<EnhancedReadOutcome>> ReadCandidatePairAsync(byte anchorItem, CancellationToken cancellationToken);
}
