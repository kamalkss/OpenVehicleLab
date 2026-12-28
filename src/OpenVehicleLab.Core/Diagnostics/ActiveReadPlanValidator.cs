using System.Collections.Frozen;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. Host-side plan validation, independent of the responder-side check. Checks run in a fixed order
/// and the first failure is the refusal: finite deadline, named target, host allowlist, verified response shape,
/// single frame, then ECU-specific declared support (discovery bitmaps are exempt from the support check).
/// </summary>
internal sealed class ActiveReadPlanValidator
{
    /// <summary>ISO 15765-2 classic CAN single frame: one PCI byte plus at most seven application bytes.</summary>
    public const int MaxSingleFrameApplicationBytes = 7;

    // Listed only so that the single-frame rule can refuse it with an exact reason. Service 09 InfoType 02 returns a
    // count byte plus 17 data bytes, which needs ISO-TP flow control. No value is ever read in this slice.
    private static readonly FrozenDictionary<(byte Service, byte Parameter), int> KnownMultiFrameDataLengths =
        new Dictionary<(byte, byte), int> { [(0x09, 0x02)] = 18 }.ToFrozenDictionary();

    private readonly ActiveReadAllowlist _hostAllowlist;
    private readonly TimeSpan _maxDeadline;

    public ActiveReadPlanValidator(ActiveReadAllowlist hostAllowlist, TimeSpan maxDeadline)
    {
        ArgumentNullException.ThrowIfNull(hostAllowlist);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDeadline, TimeSpan.Zero);
        _hostAllowlist = hostAllowlist;
        _maxDeadline = maxDeadline;
    }

    public ActiveReadPlanValidation Validate(
        ActiveReadOperation operation,
        ResponderId target,
        TimeSpan deadline,
        ActiveReadCapabilityLedger ledger)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(ledger);

        if (deadline <= TimeSpan.Zero || deadline > _maxDeadline)
        {
            return Refuse(ActiveReadRefusalReason.InvalidDeadline, operation, target,
                $"Deadline {deadline} is not in (0, {_maxDeadline}]; every request needs a finite, bounded deadline.");
        }

        if (target.IsUnknown)
        {
            return Refuse(ActiveReadRefusalReason.UnknownResponder, operation, target,
                "Target responder is unknown; a request must name an explicitly configured responder, never an inferred one.");
        }

        if (!_hostAllowlist.Allows(operation))
        {
            return Refuse(ActiveReadRefusalReason.NotAllowlistedByHost, operation, target,
                $"{operation} is not in host allowlist '{_hostAllowlist.Name}'.");
        }

        if (!TryGetExpectedDataLength(operation, out int dataLength, out bool isBitmap))
        {
            return Refuse(ActiveReadRefusalReason.NoVerifiedDefinition, operation, target,
                $"{operation} has no verified response definition ({operation.SourceReference}).");
        }

        var expected = new ExpectedActiveReadResponse((byte)(operation.Service | 0x40), operation.Parameter, target, dataLength, isBitmap);
        if (expected.ApplicationLength > MaxSingleFrameApplicationBytes)
        {
            return Refuse(ActiveReadRefusalReason.MultiFrameRefused, operation, target,
                $"{operation} expects a {expected.ApplicationLength}-byte reply, above the {MaxSingleFrameApplicationBytes}-byte single frame; "
                + "multi-frame transfers need flow control, which this slice never sends.");
        }

        if (!isBitmap)
        {
            bool? declared = ledger.Declared(target, operation.Service, operation.Parameter);
            if (declared is null)
            {
                return Refuse(ActiveReadRefusalReason.SupportNotDeclared, operation, target,
                    $"{target} has no support bitmap covering {operation}; read its bitmap before scheduling.");
            }

            if (declared == false)
            {
                return Refuse(ActiveReadRefusalReason.DeclaredUnsupported, operation, target,
                    $"{target} declared {operation} unsupported in its support bitmap.");
            }
        }

        return ActiveReadPlanValidation.Accepted(new ActiveReadPlan(operation, target, deadline, expected));
    }

    private static bool TryGetExpectedDataLength(ActiveReadOperation operation, out int dataLength, out bool isBitmap)
    {
        isBitmap = false;
        dataLength = 0;

        if (operation.Service == 0x01 && ObdCapabilityTracker.IsBitmapParameter(operation.Parameter))
        {
            isBitmap = true;
            dataLength = 4;
            return true;
        }

        if (operation.Service == 0x01 && ObdPidCatalog.TryGet(operation.Parameter, out ObdPidDefinition? definition) && definition is not null)
        {
            dataLength = definition.ExpectedByteLength;
            return true;
        }

        return KnownMultiFrameDataLengths.TryGetValue((operation.Service, operation.Parameter), out dataLength);
    }

    private static ActiveReadPlanValidation Refuse(
        ActiveReadRefusalReason reason,
        ActiveReadOperation operation,
        ResponderId target,
        string detail) =>
        ActiveReadPlanValidation.Refused(new ActiveReadRefusal(reason, detail, operation, target));
}
