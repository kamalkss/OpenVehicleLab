using System.Collections.Immutable;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>
/// The live readings of one named ECU in one clock segment. Calculations only ever see one scope, so readings from two
/// ECUs or two clocks cannot meet.
/// </summary>
internal sealed class DerivedSignalScope(string ecu, ClockSegment clock)
{
    private readonly Dictionary<string, List<DerivedInputReading>> _readings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _failures = new(StringComparer.Ordinal);

    public string Ecu { get; } = ecu;

    public int SegmentId { get; } = clock.SegmentId;

    /// <summary>Narrow-range oxygen sensor voltages, by PID.</summary>
    public SortedDictionary<byte, List<DerivedInputReading>> NarrowSensors { get; } = [];

    public bool HasWidebandSensor { get; set; }

    /// <summary>Equivalence ratios of the wide-range sensors, by PID.</summary>
    public SortedDictionary<byte, List<DerivedInputReading>> WideSensors { get; } = [];

    /// <summary>The wide-range sensors known to sit before the catalytic converter.</summary>
    public SortedDictionary<byte, IReadOnlyList<DerivedInputReading>> UpstreamWideSensors { get; } = [];

    /// <summary>Every signal with a usable value.</summary>
    public IEnumerable<string> SignalIds => _readings.Keys;

    public void Add(string signalId, DerivedInputReading reading)
    {
        if (!_readings.TryGetValue(signalId, out List<DerivedInputReading>? list))
        {
            _readings[signalId] = list = [];
        }

        list.Add(reading);
    }

    public void AddFailure(string signalId, string why) => _failures.TryAdd(signalId, why);

    public void SortByTime()
    {
        // ToList, not [..]: the short form makes the compiler reference System.Runtime.InteropServices, which Core may not.
        // LINQ sorting keeps the recorded order of equal times, which List.Sort does not promise.
        foreach (string id in _readings.Keys.ToArray())
        {
            _readings[id] = _readings[id].OrderBy(static r => r.Ticks).ToList();
        }

        foreach (byte pid in WideSensors.Keys.ToArray())
        {
            WideSensors[pid] = WideSensors[pid].OrderBy(static r => r.Ticks).ToList();
        }

        foreach (byte pid in NarrowSensors.Keys.ToArray())
        {
            NarrowSensors[pid] = NarrowSensors[pid].OrderBy(static r => r.Ticks).ToList();
        }
    }

    public IReadOnlyList<DerivedInputReading> Get(string signalId) =>
        _readings.TryGetValue(signalId, out List<DerivedInputReading>? list) ? list : [];

    public bool Mentions(string signalId) => signalId == DerivedSignalCatalog.OxygenSensor
        ? NarrowSensors.Count > 0 || HasWidebandSensor
        : _readings.ContainsKey(signalId) || _failures.ContainsKey(signalId);

    /// <summary>Names every input without a usable value, or returns null when all are there.</summary>
    public string? DescribeMissing(ImmutableArray<string> signalIds)
    {
        string[] missing = [.. signalIds.Where(id => Get(id).Count == 0).Select(id =>
            id == DerivedSignalCatalog.AdapterVoltage ? DerivedSignalInputs.NoAdapterVoltage
            : _failures.TryGetValue(id, out string? why) ? $"{id} is {why}"
            : $"{id} was not recorded from this ECU on this clock")];
        return missing.Length == 0 ? null : string.Join("; ", missing);
    }

    /// <summary>The reading closest in time, the earlier one when two are equally close. Null when none is close enough.</summary>
    public DerivedInputReading? Nearest(string signalId, long ticks, TimeSpan limit)
    {
        // The readings are sorted, so a search stays fast when a recording holds thousands of them.
        IReadOnlyList<DerivedInputReading> readings = Get(signalId);
        int after = FirstAtOrAfter(readings, ticks);
        DerivedInputReading? best = after < readings.Count ? readings[after] : null;
        if (after > 0 && (best is null || Distance(readings[after - 1].Ticks, ticks) <= Distance(best.Ticks, ticks)))
        {
            best = readings[FirstAtOrAfter(readings, readings[after - 1].Ticks)];
        }

        return best is not null && Fits(best.Ticks, ticks, limit) ? best : null;
    }

    /// <summary>Compares in whole numbers, so a reading exactly at the limit still counts.</summary>
    public bool Fits(long first, long second, TimeSpan limit) =>
        Distance(first, second) * TimeSpan.TicksPerSecond <= (decimal)limit.Ticks * clock.TickFrequencyHz;

    public decimal Seconds(long first, long last) => ((decimal)last - first) / clock.TickFrequencyHz;

    private static int FirstAtOrAfter(IReadOnlyList<DerivedInputReading> readings, long ticks)
    {
        int low = 0;
        int high = readings.Count;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            (low, high) = readings[middle].Ticks < ticks ? (middle + 1, high) : (low, middle);
        }

        return low;
    }

    private static decimal Distance(long a, long b) => Math.Abs((decimal)a - b);
}
