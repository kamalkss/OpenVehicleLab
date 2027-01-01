using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>What a car-reader connection is plugged into.</summary>
public enum CarReaderTarget
{
    /// <summary>The second board on the desk acting as an invented car. Never vehicle evidence.</summary>
    BenchPretendCar,

    /// <summary>A real, parked car.</summary>
    Car,
}

/// <summary>
/// Everything that differs between a simulator connection and a car-reader connection. Only the factories below
/// create one, so a car connection can never be recorded as a simulator or use the simulator's setup commands.
/// </summary>
public sealed record ElmConnectionProfile
{
    private ElmConnectionProfile()
    {
    }

    public required ElmSourceProvenance Provenance { get; init; }
    public required string SourceId { get; init; }
    public required string ScenarioId { get; init; }
    public required string ClockKind { get; init; }
    public required TimeSpan CommandTimeout { get; init; }
    public required ImmutableArray<ElmApprovedOperation> InitializationSequence { get; init; }
    public required int MaxCycles { get; init; }

    /// <summary>Recording ends by itself here, below the size the app can open again.</summary>
    public required int MaxRecords { get; init; }

    /// <summary>The car, or <c>null</c> for the simulator.</summary>
    public CarProfile? Car { get; init; }

    public CarReaderTarget? Target { get; init; }

    /// <summary>The car's protocol is unknown, so the connection looks for it instead of selecting one (ADR 0006).</summary>
    public bool DetectsProtocol => Car is { IsBlocked: true };

    /// <summary>The settings tried, in order, when the car's protocol is unknown.</summary>
    public ImmutableArray<ElmApprovedOperation> ProtocolCandidates { get; init; } = [];

    /// <summary>True when the other end must be the OpenVehicleLab car reader firmware.</summary>
    public bool IsCarReader => Car is not null;

    /// <summary>
    /// A car read through a generic ELM327 adapter instead of our reader. The car rules apply, and the app itself
    /// enforces what our firmware would: no request is repeated after it got no complete answer.
    /// </summary>
    public bool IsGenericAdapter { get; init; }

    /// <summary>
    /// Whether a generic adapter may be asked in the shorter "reply count" form (ADR 0004 point 14). Off until the
    /// adapter in use has been measured (CAR-70).
    /// </summary>
    public bool UseReplyCounts { get; init; }

    /// <summary>
    /// Whether a commercial adapter may be asked several current values in one request (ADR 0004 point 15). Stops for
    /// the rest of the connection at the first refusal. Never used with our own reader.
    /// </summary>
    public bool UseMultiPidRequests { get; init; }

    /// <summary>How often a commercial adapter is asked for the voltage it measures (<c>ATRV</c>). Null means never.</summary>
    public TimeSpan? AdapterVoltageInterval { get; init; }

    /// <summary>Also record every frame our reader receives, stamped by the reader's own clock (CAR-27).</summary>
    public bool RecordBroadcasts { get; init; }

    /// <summary>Record broadcasts only and never ask the car anything. Works with firmware built without a transmitter.</summary>
    public bool ListenOnly { get; init; }

    /// <summary>
    /// A recording ends by itself after this many broadcasts, well inside the storage limit of one recording. On a
    /// completely full 500 kbit/s bus that is about 6 minutes; a quieter bus takes longer.
    /// </summary>
    public int MaxBroadcastFrames { get; init; } = 1_500_000;

    /// <summary>
    /// Longer than the firmware's own 1 s listening period plus its 6 s limit for one question, so the firmware always
    /// answers first and the app never loses track of which reply belongs to which question.
    /// </summary>
    public static readonly TimeSpan CarCommandTimeout = TimeSpan.FromSeconds(9);

    public const int SimulatorMaxCycles = 500;
    public const int CarMaxRecords = 60_000;

    public static ElmConnectionProfile CreateSimulator(TimeSpan? commandTimeout = null) =>
        CreateGeneric(
            ElmSourceProvenance.Simulator,
            "ovl.acquisition.elm-simulator",
            "elm-synthetic-acquisition",
            "synthetic-elm-monotonic",
            commandTimeout);

    public static ElmConnectionProfile CreateCarReader(CarProfile car, CarReaderTarget target)
    {
        ArgumentNullException.ThrowIfNull(car);
        if (car.ProtocolCommand is null)
        {
            throw new InvalidOperationException($"{car.Name} is blocked: its connection type has not been confirmed yet.");
        }

        return new ElmConnectionProfile
        {
            Provenance = ElmSourceProvenance.LiveAdapter,
            SourceId = "ovl.acquisition.car-reader",
            ScenarioId = target == CarReaderTarget.Car ? $"car-{car.ScenarioKey}" : $"bench-pretend-{car.Id}",
            ClockKind = "host-monotonic",
            CommandTimeout = CarCommandTimeout,
            InitializationSequence =
            [
                ElmOperationPolicy.AtReset,
                ElmOperationPolicy.AtEchoOff,
                ElmOperationPolicy.AtLinefeedsOff,
                ElmOperationPolicy.AtSpacesOn,
                ElmOperationPolicy.AtHeadersOn,
                car.ProtocolCommand,
                ElmOperationPolicy.AtDescribeProtocolNumber,
            ],
            MaxCycles = int.MaxValue,
            MaxRecords = CarMaxRecords,
            Car = car,
            Target = target,
        };
    }

    /// <summary>Our own reader, used only to listen.</summary>
    public static ElmConnectionProfile CreateCarListener(CarProfile car, CarReaderTarget target)
    {
        ElmConnectionProfile reader = CreateCarReader(car, target);
        return reader with { ScenarioId = $"{reader.ScenarioId}-listen", RecordBroadcasts = true, ListenOnly = true };
    }

    public static ElmConnectionProfile CreateBluetoothAdapter(CarProfile car) =>
        CreateCarReader(car, CarReaderTarget.Car) with
        {
            SourceId = "ovl.acquisition.bluetooth-elm",
            ScenarioId = $"car-{car.ScenarioKey}-bluetooth",
            IsGenericAdapter = true,
            UseMultiPidRequests = true,
            AdapterVoltageInterval = TimeSpan.FromSeconds(15),
        };

    public static ElmConnectionProfile CreateUsbObdAdapter(CarProfile car) =>
        Looking(car, Settings(car), static known => CreateBluetoothAdapter(known) with
        {
            SourceId = "ovl.acquisition.usb-elm",
            ScenarioId = $"car-{known.ScenarioKey}-usb",
        });

    public static ElmConnectionProfile CreateBleAdapter(CarProfile car) =>
        Looking(car, Settings(car), static known => CreateBluetoothAdapter(known) with
        {
            SourceId = "ovl.acquisition.ble-elm",
            ScenarioId = $"car-{known.ScenarioKey}-ble",
        });

    /// <summary>
    /// A commercial J2534 interface, read with the same rules as a commercial adapter. Only the generic car is looked
    /// for here, on CAN 500 kbit/s: the interface's K-line and the 250 kbit/s settings are not used.
    /// </summary>
    public static ElmConnectionProfile CreateJ2534Adapter(CarProfile car)
    {
        ArgumentNullException.ThrowIfNull(car);
        static ElmConnectionProfile Build(CarProfile known) => CreateBluetoothAdapter(known) with
        {
            SourceId = "ovl.acquisition.j2534",
            ScenarioId = $"car-{known.ScenarioKey}-j2534",
        };

        return car.Id == CarProfile.GenericObd.Id
            ? Looking(car, [ElmOperationPolicy.AtProtocolCan11, ElmOperationPolicy.AtProtocolCan29], Build)
            : Build(car);
    }

    private static ImmutableArray<ElmApprovedOperation> Settings(CarProfile car)
    {
        ArgumentNullException.ThrowIfNull(car);
        ImmutableArray<ElmApprovedOperation> slower = car.Try250Kbit
            ? [ElmOperationPolicy.AtProtocolCan11At250, ElmOperationPolicy.AtProtocolCan29At250]
            : [];
        return
        [
            ElmOperationPolicy.AtProtocolCan11,
            ElmOperationPolicy.AtProtocolCan29,
            .. slower,
            ElmOperationPolicy.AtProtocolKwpFast,
            ElmOperationPolicy.AtProtocolIso9141,
        ];
    }

    /// <summary>For a car the app may look for, the session selects the protocol itself after the adapter is set up.</summary>
    private static ElmConnectionProfile Looking(
        CarProfile car, ImmutableArray<ElmApprovedOperation> candidates, Func<CarProfile, ElmConnectionProfile> build)
    {
        ArgumentNullException.ThrowIfNull(car);
        if (car is not { IsBlocked: true, CanDetectProtocol: true })
        {
            return build(car);
        }

        ElmConnectionProfile profile = build(car with { ProtocolCommand = candidates[0] });
        return profile with
        {
            Car = car,
            ProtocolCandidates = candidates,
            InitializationSequence =
            [
                .. profile.InitializationSequence.Where(op =>
                    op != candidates[0] && op != ElmOperationPolicy.AtDescribeProtocolNumber),
            ],
        };
    }

    internal static ElmConnectionProfile CreateGeneric(
        ElmSourceProvenance provenance,
        string sourceId,
        string scenarioId,
        string clockKind,
        TimeSpan? commandTimeout) =>
        new()
        {
            Provenance = provenance,
            SourceId = sourceId,
            ScenarioId = scenarioId,
            ClockKind = clockKind,
            CommandTimeout = commandTimeout ?? TimeSpan.FromSeconds(2),
            InitializationSequence = ElmOperationPolicy.InitializationSequence,
            MaxCycles = SimulatorMaxCycles,
            MaxRecords = int.MaxValue,
        };
}
