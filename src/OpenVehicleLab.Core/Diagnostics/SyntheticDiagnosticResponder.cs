using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. In-memory stand-in for the ECUs on one bus. It is not a transport and cannot reach hardware.
/// Its own allowlist is checked independently of the host validator. An accepted request is functional: every ECU
/// that would answer queues a reply, in ECU order, and the test decides when (or whether) each reply is delivered.
/// Unsupported PIDs get no reply, as in J1979 functional requests.
/// The outbox has a fixed capacity. A request whose replies would not all fit is refused whole with
/// <see cref="ActiveReadRefusalReason.CapacityExhausted"/> and queues nothing, so a request is never half answered.
/// </summary>
internal sealed class SyntheticDiagnosticResponder
{
    private readonly ActiveReadAllowlist _deviceAllowlist;
    private readonly ImmutableArray<SyntheticEcu> _ecus;
    private readonly List<SyntheticReply> _outbox = [];
    private readonly int _maxOutbox;

    public SyntheticDiagnosticResponder(ActiveReadAllowlist deviceAllowlist, IEnumerable<SyntheticEcu> ecus, int maxOutbox = 256)
    {
        ArgumentNullException.ThrowIfNull(deviceAllowlist);
        ArgumentNullException.ThrowIfNull(ecus);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOutbox, 1);
        _maxOutbox = maxOutbox;
        _deviceAllowlist = deviceAllowlist;
        _ecus = [.. ecus];
        if (_ecus.Any(static e => e.Id.IsUnknown))
        {
            throw new ArgumentException("Every synthetic ECU needs an explicit identity.", nameof(ecus));
        }
    }

    /// <summary>Requests that passed the responder-side check.</summary>
    public int AcceptedCount { get; private set; }

    /// <summary>Responder-side check. Returns null when accepted, otherwise the refusal; a refusal queues nothing.</summary>
    public ActiveReadRefusal? Accept(ActiveReadPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ActiveReadOperation operation = plan.Operation;

        if (!_deviceAllowlist.Allows(operation))
        {
            return new ActiveReadRefusal(ActiveReadRefusalReason.NotAllowlistedByResponder,
                $"{operation} is not in responder allowlist '{_deviceAllowlist.Name}'.", operation, plan.Target);
        }

        if (operation.Service != 0x01)
        {
            return new ActiveReadRefusal(ActiveReadRefusalReason.NotModelledByResponder,
                $"{operation} is outside the single-frame Service 01 slice modelled by the responder.", operation, plan.Target);
        }

        var replies = new List<SyntheticReply>(_ecus.Length);
        foreach (SyntheticEcu ecu in _ecus)
        {
            ImmutableArray<byte>? payload = BuildReply(ecu, operation.Parameter);
            if (payload is ImmutableArray<byte> bytes)
            {
                replies.Add(new SyntheticReply(ecu.Id, bytes));
            }
        }

        if (_outbox.Count + replies.Count > _maxOutbox)
        {
            return new ActiveReadRefusal(ActiveReadRefusalReason.CapacityExhausted,
                $"Responder outbox holds {_outbox.Count} of {_maxOutbox} replies; {operation} would add {replies.Count}. Drain it first; nothing was queued.",
                operation, plan.Target);
        }

        AcceptedCount++;
        _outbox.AddRange(replies);
        return null;
    }

    /// <summary>Removes and returns all queued replies in queue order.</summary>
    public ImmutableArray<SyntheticReply> DrainReplies()
    {
        ImmutableArray<SyntheticReply> replies = [.. _outbox];
        _outbox.Clear();
        return replies;
    }

    private static ImmutableArray<byte>? BuildReply(SyntheticEcu ecu, byte pid)
    {
        if (pid == 0x00)
        {
            byte[] bitmap = new byte[6];
            bitmap[0] = 0x41;
            BinaryPrimitives.WriteUInt32BigEndian(bitmap.AsSpan(2), ecu.SupportBitmap0100);
            return [.. bitmap];
        }

        if (ObdCapabilityTracker.IsBitmapParameter(pid))
        {
            return null;
        }

        bool declared = ObdCapabilityTracker.IsPidBitSet(0x00, ecu.SupportBitmap0100, pid);
        bool hasData = ecu.Data.TryGetValue(pid, out ImmutableArray<byte> data);
        bool hasFault = ecu.Faults.TryGetValue(pid, out SyntheticEcuFault fault);

        if (!hasFault)
        {
            return declared && hasData ? Positive(pid, data) : null;
        }

        return fault switch
        {
            SyntheticEcuFault.Silent => null,
            SyntheticEcuFault.NegativeConditionsNotCorrect => [0x7F, 0x01, 0x22],
            SyntheticEcuFault.PositiveDespiteBitmap when hasData => Positive(pid, data),
            SyntheticEcuFault.MultiFrameReply when hasData => [.. Positive(pid, data), 0xAA, 0xAA, 0xAA, 0xAA, 0xAA, 0xAA],
            SyntheticEcuFault.TruncatedReply when hasData && data.Length > 0 => Positive(pid, data[..^1]),
            _ => null,
        };
    }

    private static ImmutableArray<byte> Positive(byte pid, ImmutableArray<byte> data) => [0x41, pid, .. data];
}
