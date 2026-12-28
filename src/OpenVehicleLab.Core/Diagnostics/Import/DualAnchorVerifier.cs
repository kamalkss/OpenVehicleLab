using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Discovery;

namespace OpenVehicleLab.Core.Diagnostics.Import;

public sealed record DualAnchorOptions
{
    public decimal RelativeTolerance { get; init; } = 0.01m;

    /// <summary>Allowed besides the relative one, for values near zero. In the unit of the anchor.</summary>
    public decimal AbsoluteTolerance { get; init; }

    public int MinSamples { get; init; } = 10;

    public int MinDistinctValues { get; init; } = 5;

    public int ToleranceMilliseconds { get; init; } = 250;
}

public sealed record DualAnchorResult(bool Passed, int PairedSamples, int Mismatches, string? Module, string Reason);

/// <summary>CAR-29: a decoded candidate is compared with a standard reading of the same module on the same clock.</summary>
public static class DualAnchorVerifier
{
    public static DualAnchorResult Verify(
        ImmutableArray<ReferenceSample> decoded,
        ImmutableArray<ReferenceSample> anchor,
        IReadOnlyDictionary<int, long> tickRates,
        DualAnchorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tickRates);
        DualAnchorOptions limits = options ?? new();
        string?[] modules = [.. (decoded.IsDefault ? [] : decoded).Select(static s => s.Module).Distinct()];
        if (modules.Length != 1 || modules[0] is not { } module)
        {
            return new(false, 0, 0, null, "The decoded values must come from one named module.");
        }

        ReferenceSample[] own = [.. (anchor.IsDefault ? [] : anchor).Where(a => a.Module == module)];
        var pairs = new List<(decimal Decoded, decimal Anchor)>();
        foreach (ReferenceSample sample in decoded)
        {
            if (!tickRates.TryGetValue(sample.ClockSegmentId, out long rate) || rate <= 0)
            {
                continue;
            }

            ReferenceSample? nearest = own
                .Where(a => a.ClockSegmentId == sample.ClockSegmentId
                    && Math.Abs((decimal)a.Ticks - sample.Ticks) * 1000 <= (decimal)rate * limits.ToleranceMilliseconds)
                .MinBy(a => Math.Abs((decimal)a.Ticks - sample.Ticks));
            if (nearest is not null)
            {
                pairs.Add((sample.Value, nearest.Value));
            }
        }

        int distinct = pairs.Select(static p => p.Anchor).Distinct().Count();
        if (pairs.Count < limits.MinSamples || distinct < limits.MinDistinctValues)
        {
            return new(false, pairs.Count, 0, module, string.Create(CultureInfo.InvariantCulture,
                $"{pairs.Count} paired readings with {distinct} different values; {limits.MinSamples} and {limits.MinDistinctValues} needed."));
        }

        int wrong = pairs.Count(p => Math.Abs(p.Decoded - p.Anchor) > Math.Max(Math.Abs(p.Anchor) * limits.RelativeTolerance, limits.AbsoluteTolerance));
        return new(wrong == 0, pairs.Count, wrong, module, string.Create(CultureInfo.InvariantCulture,
            $"{wrong} of {pairs.Count} paired readings differed by more than the tolerance."));
    }

    /// <summary>
    /// The pack with this one signal at level 2, bound to the calibration of the recording it was checked in.
    /// Null when the check did not pass for the signal's own module, or the pack is bound to another calibration.
    /// </summary>
    public static VehicleDefinitionPack? Promote(
        VehicleDefinitionPack pack, string signalId, string anchorSignal, DualAnchorResult result, string calibrationId)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(result);
        VehicleSignalDefinition? signal = pack.Signals.FirstOrDefault(s => s.SignalId == signalId);
        if (!result.Passed || signal?.Module is null || !signal.IsFrom(result.Module)
            || string.IsNullOrWhiteSpace(calibrationId) || string.IsNullOrWhiteSpace(anchorSignal)
            || (pack.CalibrationRestriction is { } bound && !bound.Equals(calibrationId, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        return pack with
        {
            CalibrationRestriction = calibrationId,
            Signals = pack.Signals.Replace(signal, signal with
            {
                Level = 2,
                VerificationState = SignalVerificationState.IndependentlyExperimentallyVerified,
                DualAnchorReferenceSignal = anchorSignal,
            }),
        };
    }
}
