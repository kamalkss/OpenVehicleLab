using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Enhanced;

/// <summary>
/// The bounds of one dual-anchor trial: one unproven 21 or 22 signal of one module, read in turn with one standard
/// value of the same module, for at most <see cref="MaxTrialPairs"/> pairs and <see cref="MaxTrialDuration"/>.
/// </summary>
public sealed class DualAnchorTrialPlan
{
    public const int MaxTrialPairs = 20;
    public static readonly TimeSpan MaxTrialDuration = TimeSpan.FromMinutes(2);

    private readonly Func<DateTimeOffset> _clock;
    private DateTimeOffset? _end;
    private int _pairs;

    private DualAnchorTrialPlan(VehicleSignalDefinition signal, ImmutableArray<byte> request, Func<DateTimeOffset> clock)
    {
        Signal = signal;
        Request = request;
        _clock = clock;
    }

    public VehicleSignalDefinition Signal { get; }

    public EnhancedTarget Target => Signal.Target!;

    /// <summary>The one request the candidate is read with.</summary>
    public ImmutableArray<byte> Request { get; }

    /// <exception cref="InvalidOperationException">This signal may not be tried. Nothing was sent.</exception>
    public static DualAnchorTrialPlan Create(
        VehicleDefinitionValidationResult definition, string signalId, Func<DateTimeOffset> clock)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(clock);
        if (definition is not { IsValid: true, Pack: { } pack } || !VehicleDefinitionEvaluator.AllowsDecoding(definition.ApplicabilityStatus))
        {
            throw new InvalidOperationException("The definition pack does not apply to this car.");
        }

        VehicleSignalDefinition signal = pack.Signals.FirstOrDefault(s => s.SignalId == signalId)
            ?? throw new InvalidOperationException("The pack has no signal of that name.");
        if (EnhancedReadGuard.MayBeAsked(signal))
        {
            throw new InvalidOperationException("This signal is already verified; a trial is only for a candidate.");
        }

        if (signal.Target is not { ExtendedAddress: null } target)
        {
            throw new InvalidOperationException("A candidate is tried only on a module with a plain address, where a standard value can be read too.");
        }

        ImmutableArray<byte> request = (signal.ServiceId, signal.DataIdentifier) switch
        {
            (0x21, >= 0 and <= 0xFF) => [0x21, (byte)signal.DataIdentifier],
            (0x22, >= 0 and <= 0xFFFF) => [0x22, (byte)(signal.DataIdentifier >> 8), (byte)signal.DataIdentifier],
            _ => throw new InvalidOperationException("Only a 21 or 22 signal can be tried."),
        };
        return EnhancedReadGuard.Refusal(target, request.AsSpan()) is { } refusal
            ? throw new InvalidOperationException(refusal)
            : new DualAnchorTrialPlan(signal, request, clock);
    }

    /// <summary>Counts one more pair before it is read.</summary>
    /// <returns>The standard request for the anchor value.</returns>
    /// <exception cref="InvalidOperationException">The anchor is not allowed, or the trial is at its limit. Nothing was sent.</exception>
    public ImmutableArray<byte> NextPair(byte anchorItem)
    {
        if (!EnhancedReadGuard.IsAnchorItem(anchorItem))
        {
            throw new InvalidOperationException("That standard value is not one of the anchors.");
        }

        _end ??= _clock() + MaxTrialDuration;
        if (_pairs >= MaxTrialPairs || _clock() >= _end)
        {
            throw new InvalidOperationException("The trial is at its limit of pairs or time.");
        }

        _pairs++;
        return [0x01, anchorItem];
    }
}
