using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Simulation;

/// <summary>
/// Single-use deterministic synthetic observation source executing an approved ScenarioDefinition.
/// </summary>
public sealed class DeterministicScenarioSource : IObservationSource
{
    private readonly ScenarioDefinition _scenario;
    private readonly SingleUseSourceGuard _guard = new();
    private long _emittedEventCount;

    public DeterministicScenarioSource(ScenarioDefinition scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (!ScenarioCatalog.KnownScenarioIds.Contains(scenario.ScenarioId, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Unsupported scenario '{scenario.ScenarioId}'. Allowed scenarios: {string.Join(", ", ScenarioCatalog.KnownScenarioIds)}.",
                nameof(scenario)
            );
        }

        // Fixed quality/disruption fixtures emit deterministic built-in event sequences;
        // reject custom ScenarioDefinition overrides that cannot change fixed event positions.
        if (
            scenario.ScenarioId
                is ScenarioCatalog.QualityAndAbsenceId or ScenarioCatalog.DisruptionAndResetId
            && (
                !ScenarioCatalog.TryCreate(scenario.ScenarioId, scenario.Seed, out ScenarioDefinition? fixedCatalog)
                || scenario != fixedCatalog
            )
        )
        {
            throw new ArgumentException(
                $"Scenario '{scenario.ScenarioId}' is a fixed fixture and does not accept custom duration/cadence/maxEvents overrides; use ScenarioCatalog.",
                nameof(scenario)
            );
        }

        _scenario = scenario;
        var provenance = new Provenance(
            origin: EvidenceOrigin.Synthetic,
            acquisitionMethod: AcquisitionMethod.Generator,
            verification: ProvenanceVerification.SyntheticDeclared,
            sourceId: "synthetic.simulator",
            sourceVersion: ScenarioDefinition.GeneratorVersion,
            generatorId: ScenarioDefinition.GeneratorId,
            generatorVersion: ScenarioDefinition.GeneratorVersion,
            scenarioId: scenario.ScenarioId,
            scenarioVersion: scenario.ScenarioVersion,
            scenarioContentHash: GetCustomScenarioContentHash(scenario),
            seed: scenario.Seed
        );
        long? expectedObservations = scenario.ScenarioId switch
        {
            ScenarioCatalog.CleanWarmupId or ScenarioCatalog.CleanWarmup5MinId => checked(
                (scenario.DurationTicks - 1) / scenario.EngineSpeedCadenceTicks
                + 1
                + (scenario.DurationTicks - 1) / scenario.CoolantCadenceTicks
                + 1
            ),
            _ => null,
        };
        Descriptor = new SourceDescriptor(provenance, expectedObservationCount: expectedObservations);
    }

    public SourceDescriptor Descriptor { get; }
    public long EmittedEventCount => Volatile.Read(ref _emittedEventCount);

    public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
    {
        _guard.ThrowIfDisposed();
        return ReadCoreAsync(cancellationToken);
    }

    private async IAsyncEnumerable<SourceEvent> ReadCoreAsync(
        CancellationToken readToken,
        [EnumeratorCancellation] CancellationToken enumeratorToken = default
    )
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            readToken,
            enumeratorToken
        );
        CancellationToken ct = linked.Token;
        _guard.AcquireForEnumeration();
        ct.ThrowIfCancellationRequested();
        foreach (SourceEvent ev in StreamEvents())
        {
            ct.ThrowIfCancellationRequested();
            _guard.ThrowIfDisposed();
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            _guard.ThrowIfDisposed();
            Interlocked.Increment(ref _emittedEventCount);
            yield return ev;
        }
    }

    public ValueTask DisposeAsync()
    {
        _guard.MarkDisposed();
        return ValueTask.CompletedTask;
    }

    // Versioned catalog settings already have an identity; preserve existing catalog golden bytes.
    private static string? GetCustomScenarioContentHash(ScenarioDefinition scenario)
    {
        if (ScenarioCatalog.TryCreate(scenario.ScenarioId, scenario.Seed, out ScenarioDefinition? catalog)
            && scenario == catalog)
        {
            return null;
        }

        string configuration = FormattableString.Invariant(
            $"ovl-scenario-config-1:{scenario.DurationTicks}:{scenario.TickFrequencyHz}:{scenario.EngineSpeedCadenceTicks}:{scenario.CoolantCadenceTicks}:{scenario.MaxEvents}"
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configuration))).ToLowerInvariant();
    }

    private IEnumerable<SourceEvent> StreamEvents() =>
        _scenario.ScenarioId switch
        {
            ScenarioCatalog.CleanWarmupId or ScenarioCatalog.CleanWarmup5MinId =>
                StreamCleanWarmup(),
            ScenarioCatalog.QualityAndAbsenceId => StreamQualityAndAbsence(),
            ScenarioCatalog.DisruptionAndResetId => StreamDisruptionAndReset(),
            _ => throw new InvalidOperationException(
                $"Unsupported scenario '{_scenario.ScenarioId}'."
            ),
        };

    private IEnumerable<SourceEvent> StreamCleanWarmup()
    {
        var rng = new SplitMix64(_scenario.Seed);
        var seg1 = new ClockSegment(
            segmentId: 1,
            sourceId: Descriptor.Provenance.SourceId,
            clockKind: "virtual-monotonic",
            tickFrequencyHz: _scenario.TickFrequencyHz,
            bootId: "sim-boot-1",
            resolutionTicks: 1
        );
        yield return new ClockSegmentAnnouncement(seg1);
        long seq = 0;
        long nextRpmTick = 0;
        long nextCoolantTick = 0;
        long coolantStep = 0;
        // Incremental O(Events) streaming generator — zero full-session list materialization.
        while (nextRpmTick < _scenario.DurationTicks || nextCoolantTick < _scenario.DurationTicks)
        {
            long tick = Math.Min(nextRpmTick, nextCoolantTick);
            if (nextRpmTick == tick && nextRpmTick < _scenario.DurationTicks)
            {
                long jitter = rng.NextInt64Range(-15, 16);
                long rpmTenths = checked(7500 + jitter * 10);
                yield return new SampleObservationEvent(
                    new ClockTimestamp(1, tick),
                    new SampleMeasurement(
                        "synthetic.engine_speed",
                        CapabilityAvailability.Supported,
                        SampleValidity.Valid,
                        "rpm",
                        new FixedPointValue(rpmTenths, -1)
                    ),
                    channel: "sim.ch0",
                    sourceSequence: ++seq
                );
                nextRpmTick = checked(nextRpmTick + _scenario.EngineSpeedCadenceTicks);
            }

            if (nextCoolantTick == tick && nextCoolantTick < _scenario.DurationTicks)
            {
                long tempTenths = checked(200 + coolantStep * 25);
                coolantStep++;
                yield return new SampleObservationEvent(
                    new ClockTimestamp(1, tick),
                    new SampleMeasurement(
                        "synthetic.coolant_temp",
                        CapabilityAvailability.Supported,
                        SampleValidity.Valid,
                        "degC",
                        new FixedPointValue(tempTenths, -1)
                    ),
                    channel: "sim.ch0",
                    sourceSequence: ++seq
                );
                nextCoolantTick = checked(nextCoolantTick + _scenario.CoolantCadenceTicks);
            }
        }
    }

    private IEnumerable<SourceEvent> StreamQualityAndAbsence()
    {
        var seg1 = new ClockSegment(
            1,
            Descriptor.Provenance.SourceId,
            "virtual-monotonic",
            _scenario.TickFrequencyHz,
            "sim-boot-1",
            1
        );
        yield return new ClockSegmentAnnouncement(seg1);
        long seq = 0;
        yield return new SampleObservationEvent(
            new ClockTimestamp(1, 0),
            new SampleMeasurement(
                "synthetic.engine_speed",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                new FixedPointValue(0, -1)
            ),
            "sim.ch0",
            ++seq
        );
        yield return new SampleObservationEvent(
            new ClockTimestamp(1, 1_000),
            new SampleMeasurement(
                "synthetic.engine_speed",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                new FixedPointValue(8950, -1)
            ),
            "sim.ch0",
            ++seq
        );
        yield return new SampleObservationEvent(
            new ClockTimestamp(1, 2_000),
            new SampleMeasurement(
                "synthetic.ambient_temp",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "degC",
                new FixedPointValue(-55, -1)
            ),
            "sim.ch0",
            ++seq
        );
        yield return new SampleObservationEvent(
            new ClockTimestamp(1, 3_000),
            new SampleMeasurement(
                "synthetic.coolant_temp",
                CapabilityAvailability.Supported,
                SampleValidity.Missing,
                "degC",
                null
            ),
            "sim.ch0",
            ++seq
        );
        yield return new SampleObservationEvent(
            new ClockTimestamp(1, 4_000),
            new SampleMeasurement(
                "synthetic.oil_pressure",
                CapabilityAvailability.Unsupported,
                SampleValidity.Missing,
                null,
                null
            ),
            "sim.ch0",
            ++seq
        );
        yield return new SampleObservationEvent(
            new ClockTimestamp(1, 5_000),
            new SampleMeasurement(
                "synthetic.coolant_temp",
                CapabilityAvailability.Supported,
                SampleValidity.Invalid,
                "degC",
                null
            ),
            "sim.ch0",
            ++seq
        );
        OwnedBytes raw = new SyntheticRawPayloadV1(
            SyntheticRawPayloadV1.SignalTagEngineSpeed,
            2968
        ).Encode();
        yield return new RawObservationEvent(new ClockTimestamp(1, 5_500), raw, "sim.raw0", ++seq);
    }

    private IEnumerable<SourceEvent> StreamDisruptionAndReset()
    {
        var seg1 = new ClockSegment(
            1,
            Descriptor.Provenance.SourceId,
            "virtual-monotonic",
            _scenario.TickFrequencyHz,
            "sim-boot-1",
            1
        );
        yield return new ClockSegmentAnnouncement(seg1);
        yield return new SampleObservationEvent(
            new ClockTimestamp(1, 0),
            new SampleMeasurement(
                "synthetic.engine_speed",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                new FixedPointValue(7800, -1)
            ),
            "sim.ch0",
            sourceSequence: 1
        );
        yield return new SampleObservationEvent(
            new ClockTimestamp(1, 1_000),
            new SampleMeasurement(
                "synthetic.engine_speed",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                new FixedPointValue(7800, -1)
            ),
            "sim.ch0",
            sourceSequence: 1
        );
        yield return new QualityEvent(
            new ClockTimestamp(1, 1_000),
            QualityKind.DuplicateSequence,
            stage: "source",
            knownCount: 1,
            channel: "sim.ch0",
            sourceSequence: 1,
            sequenceStart: 1,
            sequenceEnd: 1
        );
        yield return new QualityEvent(
            new ClockTimestamp(1, 2_000),
            QualityKind.KnownGap,
            stage: "source",
            knownCount: 3,
            channel: "sim.ch0",
            sourceSequence: null,
            sequenceStart: 2,
            sequenceEnd: 4
        );
        yield return new QualityEvent(
            new ClockTimestamp(1, 4_000),
            QualityKind.UnknownGap,
            stage: "transport",
            knownCount: null,
            channel: "sim.ch0"
        );
        var seg2 = new ClockSegment(
            2,
            Descriptor.Provenance.SourceId,
            "virtual-monotonic",
            _scenario.TickFrequencyHz,
            "sim-boot-2",
            1
        );
        yield return new ClockSegmentAnnouncement(seg2);
        yield return new QualityEvent(
            new ClockTimestamp(2, 0),
            QualityKind.ClockReset,
            stage: "source",
            knownCount: 1,
            channel: "sim.ch0"
        );
        yield return new SampleObservationEvent(
            new ClockTimestamp(2, 500),
            new SampleMeasurement(
                "synthetic.engine_speed",
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                new FixedPointValue(8100, -1)
            ),
            "sim.ch0",
            sourceSequence: 0
        );
        OwnedBytes raw = new SyntheticRawPayloadV1(
            SyntheticRawPayloadV1.SignalTagCoolant,
            880
        ).Encode();
        yield return new RawObservationEvent(
            new ClockTimestamp(2, 1_000),
            raw,
            "sim.raw0",
            sourceSequence: 1
        );
    }
}
