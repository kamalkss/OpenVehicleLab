using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

/// <summary>
/// Closed hierarchy of events emitted by an IObservationSource.
/// Sources never assign authoritative recorder append indexes.
/// </summary>
public abstract record SourceEvent;
