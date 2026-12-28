using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Simulation;

public sealed record ScenarioDefinition
{
    public const string GeneratorId = "ovl-sim";
    public const string GeneratorVersion = "1.0.0";
    public const long DefaultTickFrequencyHz = 1_000;

    public ScenarioDefinition(
        string scenarioId,
        string scenarioVersion,
        ulong seed,
        long durationTicks,
        long tickFrequencyHz,
        long engineSpeedCadenceTicks,
        long coolantCadenceTicks,
        int maxEvents
    )
    {
        ScenarioId = DomainValidation.ValidateIdentifier(scenarioId, nameof(scenarioId));
        ScenarioVersion = DomainValidation.ValidateIdentifier(
            scenarioVersion,
            nameof(scenarioVersion)
        );
        if (durationTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(durationTicks),
                durationTicks,
                "Duration ticks must be positive."
            );
        }

        if (tickFrequencyHz <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickFrequencyHz),
                tickFrequencyHz,
                "Tick frequency must be positive."
            );
        }

        if (engineSpeedCadenceTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(engineSpeedCadenceTicks),
                engineSpeedCadenceTicks,
                "Engine speed cadence must be positive."
            );
        }

        if (coolantCadenceTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(coolantCadenceTicks),
                coolantCadenceTicks,
                "Coolant cadence must be positive."
            );
        }

        if (maxEvents <= 0 || maxEvents > EvidenceLimits.DefaultMaxRecords)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxEvents),
                maxEvents,
                $"MaxEvents must be in [1, {EvidenceLimits.DefaultMaxRecords}]."
            );
        }

        // Half-open interval [0, durationTicks): count = ceil(duration / cadence)
        long engineCount = checked((durationTicks - 1) / engineSpeedCadenceTicks + 1);
        long coolantCount = checked((durationTicks - 1) / coolantCadenceTicks + 1);
        long estimated = checked(engineCount + coolantCount);
        if (estimated > maxEvents)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxEvents),
                estimated,
                $"Estimated measurement count ({estimated}) exceeds configured maxEvents ({maxEvents})."
            );
        }

        Seed = seed;
        DurationTicks = durationTicks;
        TickFrequencyHz = tickFrequencyHz;
        EngineSpeedCadenceTicks = engineSpeedCadenceTicks;
        CoolantCadenceTicks = coolantCadenceTicks;
        MaxEvents = maxEvents;
    }

    public string ScenarioId { get; }
    public string ScenarioVersion { get; }
    public ulong Seed { get; }
    public long DurationTicks { get; }
    public long TickFrequencyHz { get; }
    public long EngineSpeedCadenceTicks { get; }
    public long CoolantCadenceTicks { get; }
    public int MaxEvents { get; }
}
