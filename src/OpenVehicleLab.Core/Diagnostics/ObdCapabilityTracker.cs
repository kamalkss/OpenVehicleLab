using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Multi-ECU, multi-range SAE J1979 capability-discovery tracker.
/// Keeps support evidence strictly keyed by (named ECU, service), supports out-of-order bitmaps,
/// preserves supported-but-undecoded parameters, and detects contradictions against positive responses.
/// </summary>
public sealed class ObdCapabilityTracker
{
    private readonly Dictionary<(string Ecu, byte ServiceId), EcuServiceDiscovery> _byEcuService = new();
    private readonly List<ObdCapabilityConflict> _conflicts = [];
    private readonly List<ObdCapabilitySummary> _anonymousSummaries = [];

    public IReadOnlyList<ObdCapabilityConflict> Conflicts => _conflicts;

    public static bool IsBitmapParameter(byte pid) =>
        pid is 0x00 or 0x20 or 0x40 or 0x60 or 0x80 or 0xA0 or 0xC0;

    public static bool IsPidBitSet(byte rangeBase, uint mask, byte pid)
    {
        if (pid <= rangeBase || pid > rangeBase + 0x20)
        {
            return false;
        }

        int bitShift = 31 - (pid - rangeBase - 1);
        return (mask & (1u << bitShift)) != 0;
    }

    public void RecordBitmap(
        string? sourceEcu,
        byte serviceId,
        byte rangeBase,
        uint mask,
        string rawHex,
        DiagnosticEvidenceReference? evidenceRef = null)
    {
        if (!IsBitmapParameter(rangeBase))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(sourceEcu))
        {
            // Never merge unknown ECU identities into one shared capability table.
            (ImmutableArray<byte> sup, ImmutableArray<byte> undec, ImmutableArray<byte> unsup) = SummarizeSingleMask(rangeBase, mask);
            _anonymousSummaries.Add(new ObdCapabilitySummary(
                "(unknown-ecu)",
                serviceId,
                [rangeBase],
                sup,
                undec,
                unsup,
                ImmutableDictionary<byte, string>.Empty.Add(rangeBase, rawHex),
                "UnassociatedBitmap(UnknownEcu)"));
            return;
        }

        string ecu = sourceEcu.Trim();
        var key = (ecu, serviceId);
        if (!_byEcuService.TryGetValue(key, out EcuServiceDiscovery? entry))
        {
            entry = new EcuServiceDiscovery(ecu, serviceId);
            _byEcuService[key] = entry;
        }

        entry.Bitmaps[rangeBase] = new BitmapRecord(mask, rawHex, evidenceRef);

        foreach ((byte observedPid, DiagnosticEvidenceReference? obsRef) in entry.PositiveObservations)
        {
            byte observedRange = GetRangeBase(observedPid);
            if (observedRange == rangeBase && !IsPidBitSet(rangeBase, mask, observedPid))
            {
                _conflicts.Add(new ObdCapabilityConflict(
                    ecu,
                    serviceId,
                    observedPid,
                    $"Bitmap range 0x{rangeBase:X2} on ECU '{ecu}' (service 0x{serviceId:X2}) marks PID 0x{observedPid:X2} unsupported, contradicting an observed positive response.",
                    evidenceRef,
                    obsRef));
            }
        }
    }

    public CapabilityAvailability? GetDeclaredAvailability(string? sourceEcu, byte serviceId, byte pid)
    {
        if (string.IsNullOrWhiteSpace(sourceEcu) || pid == 0 || pid > 0xE0)
        {
            return null;
        }

        string ecu = sourceEcu.Trim();
        if (!_byEcuService.TryGetValue((ecu, serviceId), out EcuServiceDiscovery? entry))
        {
            return null;
        }

        byte rangeBase = GetRangeBase(pid);
        if (!entry.Bitmaps.TryGetValue(rangeBase, out BitmapRecord? bitmap))
        {
            // Missing later bitmap does not prove later PIDs are unsupported.
            return CapabilityAvailability.Unknown;
        }

        return IsPidBitSet(rangeBase, bitmap.Mask, pid)
            ? CapabilityAvailability.Supported
            : CapabilityAvailability.Unsupported;
    }

    public void RecordPositiveObservation(
        string? sourceEcu,
        byte serviceId,
        byte pid,
        DiagnosticEvidenceReference? evidenceRef = null)
    {
        if (string.IsNullOrWhiteSpace(sourceEcu) || pid == 0 || pid > 0xE0)
        {
            return;
        }

        string ecu = sourceEcu.Trim();
        var key = (ecu, serviceId);
        if (!_byEcuService.TryGetValue(key, out EcuServiceDiscovery? entry))
        {
            entry = new EcuServiceDiscovery(ecu, serviceId);
            _byEcuService[key] = entry;
        }

        entry.PositiveObservations.Add((pid, evidenceRef));

        byte rangeBase = GetRangeBase(pid);
        if (entry.Bitmaps.TryGetValue(rangeBase, out BitmapRecord? bitmap) && !IsPidBitSet(rangeBase, bitmap.Mask, pid))
        {
            _conflicts.Add(new ObdCapabilityConflict(
                ecu,
                serviceId,
                pid,
                $"Positive response for PID 0x{pid:X2} on ECU '{ecu}' (service 0x{serviceId:X2}) contradicts bitmap range 0x{rangeBase:X2}.",
                bitmap.Evidence,
                evidenceRef));
        }
    }

    public ImmutableArray<ObdCapabilitySummary> BuildSummaries()
    {
        var list = ImmutableArray.CreateBuilder<ObdCapabilitySummary>(_byEcuService.Count + _anonymousSummaries.Count);
        foreach (EcuServiceDiscovery entry in _byEcuService.Values.OrderBy(static e => e.Ecu, StringComparer.Ordinal).ThenBy(static e => e.ServiceId))
        {
            var ranges = entry.Bitmaps.Keys.OrderBy(static r => r).ToImmutableArray();
            var supported = new SortedSet<byte>();
            var undecoded = new SortedSet<byte>();
            var unsupported = new SortedSet<byte>();
            var rawHexMap = ImmutableDictionary.CreateBuilder<byte, string>();

            foreach ((byte rangeBase, BitmapRecord rec) in entry.Bitmaps)
            {
                rawHexMap[rangeBase] = rec.RawHex;
                for (int offset = 1; offset <= 0x20; offset++)
                {
                    byte pid = (byte)(rangeBase + offset);
                    if (IsPidBitSet(rangeBase, rec.Mask, pid))
                    {
                        supported.Add(pid);
                        if (!IsBitmapParameter(pid) && pid != 0x01 && pid != 0x02 && pid != 0x03 && !ObdOxygenSensorReading.IsWidebandPid(pid) && !ObdPidCatalog.TryGet(pid, out _))
                        {
                            undecoded.Add(pid);
                        }
                    }
                    else
                    {
                        unsupported.Add(pid);
                    }
                }
            }

            bool hasMissingContinuation = ranges.Any(r =>
            {
                byte nextRange = (byte)(r + 0x20);
                return nextRange <= 0xC0
                    && IsPidBitSet(r, entry.Bitmaps[r].Mask, nextRange)
                    && !entry.Bitmaps.ContainsKey(nextRange);
            });

            string status = ranges.Length == 0
                ? "NoDiscoveryBitmapRecorded"
                : hasMissingContinuation
                    ? "PartialDiscovery(ContinuationPending)"
                    : "Discovered";

            list.Add(new ObdCapabilitySummary(
                entry.Ecu,
                entry.ServiceId,
                ranges,
                [.. supported],
                [.. undecoded],
                [.. unsupported],
                rawHexMap.ToImmutable(),
                status));
        }

        list.AddRange(_anonymousSummaries);
        return list.ToImmutable();
    }

    private static byte GetRangeBase(byte pid) => (byte)(((pid - 1) / 0x20) * 0x20);

    private static (ImmutableArray<byte> Supported, ImmutableArray<byte> Undecoded, ImmutableArray<byte> Unsupported)
        SummarizeSingleMask(byte rangeBase, uint mask)
    {
        var sup = ImmutableArray.CreateBuilder<byte>();
        var undec = ImmutableArray.CreateBuilder<byte>();
        var unsup = ImmutableArray.CreateBuilder<byte>();
        for (int offset = 1; offset <= 0x20; offset++)
        {
            byte pid = (byte)(rangeBase + offset);
            if (IsPidBitSet(rangeBase, mask, pid))
            {
                    sup.Add(pid);
                    if (!IsBitmapParameter(pid) && pid != 0x01 && pid != 0x02 && pid != 0x03 && !ObdOxygenSensorReading.IsWidebandPid(pid) && !ObdPidCatalog.TryGet(pid, out _))
                    {
                        undec.Add(pid);
                    }
            }
            else
            {
                unsup.Add(pid);
            }
        }

        return (sup.ToImmutable(), undec.ToImmutable(), unsup.ToImmutable());
    }

    private sealed record BitmapRecord(uint Mask, string RawHex, DiagnosticEvidenceReference? Evidence);

    private sealed class EcuServiceDiscovery(string ecu, byte serviceId)
    {
        public string Ecu { get; } = ecu;
        public byte ServiceId { get; } = serviceId;
        public Dictionary<byte, BitmapRecord> Bitmaps { get; } = [];
        public List<(byte Pid, DiagnosticEvidenceReference? Evidence)> PositiveObservations { get; } = [];
    }
}
