using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Simulation;

public static class ScenarioCatalog
{
    public const string CleanWarmupId = "clean-warmup";
    public const string CleanWarmup5MinId = "clean-warmup-5m";
    public const string QualityAndAbsenceId = "quality-and-absence";
    public const string DisruptionAndResetId = "disruption-and-reset";
    public const string ObdDiagnosticDemoId = SyntheticObdDiagnosticSource.ScenarioId;
    public static IReadOnlyList<string> KnownScenarioIds { get; } =
    [CleanWarmupId, CleanWarmup5MinId, QualityAndAbsenceId, DisruptionAndResetId, ObdDiagnosticDemoId];

    public static bool IsKnown(string scenarioId) =>
        KnownScenarioIds.Contains(scenarioId, StringComparer.Ordinal);

    public static bool TryCreate(string scenarioId, ulong seed, out ScenarioDefinition? definition)
    {
        definition = scenarioId switch
        {
            CleanWarmupId => new ScenarioDefinition(
                scenarioId: CleanWarmupId,
                scenarioVersion: "1.0",
                seed: seed,
                durationTicks: 10_000,
                tickFrequencyHz: ScenarioDefinition.DefaultTickFrequencyHz,
                engineSpeedCadenceTicks: 1_000,
                coolantCadenceTicks: 2_000,
                maxEvents: 1_000
            ),
            CleanWarmup5MinId => new ScenarioDefinition(
                scenarioId: CleanWarmup5MinId,
                scenarioVersion: "1.0",
                seed: seed,
                durationTicks: 300_000,
                tickFrequencyHz: ScenarioDefinition.DefaultTickFrequencyHz,
                engineSpeedCadenceTicks: 1_000,
                coolantCadenceTicks: 2_000,
                maxEvents: 1_000
            ),
            QualityAndAbsenceId => new ScenarioDefinition(
                scenarioId: QualityAndAbsenceId,
                scenarioVersion: "1.0",
                seed: seed,
                durationTicks: 6_000,
                tickFrequencyHz: ScenarioDefinition.DefaultTickFrequencyHz,
                engineSpeedCadenceTicks: 1_000,
                coolantCadenceTicks: 2_000,
                maxEvents: 1_000
            ),
            DisruptionAndResetId => new ScenarioDefinition(
                scenarioId: DisruptionAndResetId,
                scenarioVersion: "1.0",
                seed: seed,
                durationTicks: 10_000,
                tickFrequencyHz: ScenarioDefinition.DefaultTickFrequencyHz,
                engineSpeedCadenceTicks: 1_000,
                coolantCadenceTicks: 2_000,
                maxEvents: 1_000
            ),
            _ => null,
        };
        return definition is not null;
    }

    public static DeterministicScenarioSource CreateSource(string scenarioId, ulong seed)
    {
        if (!TryCreate(scenarioId, seed, out ScenarioDefinition? definition) || definition is null)
        {
            throw new ArgumentException(
                $"Unknown scenario '{scenarioId}'. Available scenarios: {string.Join(", ", KnownScenarioIds)}.",
                nameof(scenarioId)
            );
        }

        return new DeterministicScenarioSource(definition);
    }

    public static IObservationSource CreateObservationSource(string scenarioId, ulong seed)
    {
        if (string.Equals(scenarioId, ObdDiagnosticDemoId, StringComparison.Ordinal))
        {
            return new SyntheticObdDiagnosticSource(seed);
        }

        return CreateSource(scenarioId, seed);
    }
}
