using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Enhanced;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Where one module is asked and where it answers.</summary>
/// <param name="ExtendedAddress">The module's own byte behind a gateway such as 0x750.</param>
public sealed record EnhancedTarget(string TxCanId, string RxCanId, byte? ExtendedAddress = null)
{
    /// <summary>The name replies are saved under, such as 7E8, 758:2A or 18DAF110.</summary>
    public string Module => ExtendedAddress is { } extended
        ? string.Create(CultureInfo.InvariantCulture, $"{RxCanId}:{extended:X2}")
        : RxCanId;
}

/// <summary>
/// The limit on what may be asked of a module other than the standard OBD ones. Only reads pass. The airbag computers
/// (Toyota, VAG, Mazda and Ford, Honda) and the Honda multi-purpose camera are never asked, whatever make is chosen,
/// and neither is the vehicle number.
/// </summary>
public static class EnhancedReadGuard
{
    private const uint Gateway = 0x750;
    private const uint ToyotaAirbag = 0x780;

    // Never asked, in either direction: the VAG airbag (715 / 77F) and the Ford and Mazda restraint module (737 / 73F).
    private static readonly uint[] ExcludedIds = [0x715, 0x77F, 0x737, 0x73F];

    // 29-bit module addresses that are never asked: the Honda airbag and multi-purpose camera.
    private static readonly byte[] ExcludedModules = [0x53, 0xB0];

    /// <summary>Why this address is not allowed, or null when it is.</summary>
    public static string? AddressProblem(EnhancedTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        string tx = target.TxCanId;
        string rx = target.RxCanId;
        if (!TryHex(tx, out uint request) || !TryHex(rx, out uint reply))
        {
            return "An address is not a CAN identifier.";
        }

        if (tx.Length == 3 && rx.Length == 3)
        {
            if (request is < 0x700 or > 0x7F7 or ToyotaAirbag or 0x7DF || ExcludedIds.Contains(request) || ExcludedIds.Contains(reply))
            {
                return $"Module address {tx} is not one that may be asked.";
            }

            if (reply != request + 8 && BrandSafeModuleCatalog.UnusualReply(tx) != rx)
            {
                return $"A module asked on {tx} answers on {request + 8:X3}.";
            }

            return target.ExtendedAddress is not null && request != Gateway
                ? "Only the gateway at 750 takes an extra address byte."
                : null;
        }

        if (tx.Length != 8 || rx.Length != 8 || request >> 16 != 0x18DA || target.ExtendedAddress is not null)
        {
            return "Not an 11-bit or 29-bit diagnostic address pair.";
        }

        byte module = (byte)(request >> 8);
        byte tester = (byte)request;
        if (tester is not (0xF1 or 0xE0) || module == tester || ExcludedModules.Contains(module))
        {
            return $"Module address {tx} is not one that may be asked.";
        }

        return reply == (0x18DA0000u | ((uint)tester << 8) | module) ? null : "The reply address does not belong to the request.";
    }

    /// <summary>
    /// A standard OBD read that a gate G4 link may also send, always to one module and never to 7DF: a few live values
    /// (mode 01) used as anchors, and, for engine and gearbox only, fault codes (03, 07) and module IDs (09 04, 06, 0A).
    /// </summary>
    public static bool IsStandardRead(EnhancedTarget target, ReadOnlySpan<byte> request)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (AddressProblem(target) is not null || target.ExtendedAddress is not null)
        {
            return false;
        }

        return request switch
        {
            [0x01, var item] => IsAnchorItem(item),
            [0x03] or [0x07] or [0x09, 0x04 or 0x06 or 0x0A] => IsPowertrain(target),
            _ => false,
        };
    }

    /// <summary>Coolant, engine speed, vehicle speed, intake air temperature and module voltage.</summary>
    public static bool IsAnchorItem(byte item) => item is 0x05 or 0x0C or 0x0D or 0x0F or 0x42;

    /// <summary>The usual engine and gearbox addresses, which answer standard OBD.</summary>
    public static bool IsPowertrain(EnhancedTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return target.TxCanId.ToUpperInvariant() is "7E0" or "7E1" or "18DA10F1" or "18DA18F1";
    }

    /// <summary>Why this exact request may not be sent, or null when it is a read that may.</summary>
    public static string? Refusal(EnhancedTarget target, ReadOnlySpan<byte> request)
    {
        return AddressProblem(target) ?? ServiceRefusal(request);
    }

    /// <summary>Why these request bytes are not one of the listed reads, whatever carries them; null when they are.</summary>
    public static string? ServiceRefusal(ReadOnlySpan<byte> request)
    {
        bool read = request switch
        {
            [0x19, 0x01 or 0x02, _] => true,
            [0x19, 0x04 or 0x06, _, _, _, _] => true,
            [0x19, 0x0A] => true,
            [0x19, 0x42, _, _, _] => true,
            [0x19, 0x55, _] => true,
            // KWP2000 "codes by status", in its two plain read forms only. Clearing is another service (14) and stays refused.
            [0x18, 0x00 or 0x02, 0xFF, 0x00] => true,
            [0x21, _] => true,
            [0x22, var high, var low] => !IsVehicleNumber((ushort)((high << 8) | low)),
            _ => false,
        };
        return read ? null : "Only the listed reads may be sent to a module.";
    }

    /// <summary>The vehicle number: its own identifier, and the copy of OBD item 09 02 under F802.</summary>
    public static bool IsVehicleNumber(ushort identifier) => identifier is 0xF190 or 0xF802;

    /// <summary>A meaning that is only reported (level 0) or only reviewed (level 1) is not asked for.</summary>
    public static bool MayBeAsked(VehicleSignalDefinition signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return signal.Level >= 2 && !IsUnproven(signal.VerificationState);
    }

    /// <summary>A meaning in one of these states is never asked for, whatever level it claims.</summary>
    public static bool IsUnproven(SignalVerificationState? state) => state is SignalVerificationState.Candidate
        or SignalVerificationState.Conflicting or SignalVerificationState.Unknown or SignalVerificationState.DemonstratedUnsupported;

    private static bool TryHex(string text, out uint value)
    {
        value = 0;
        return text is { Length: 3 or 8 } && uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>Stops asking a module, or a question, that did not work. It lasts for one session.</summary>
public sealed class EnhancedEcuQuarantine
{
    private const int TimeoutsAllowed = 2;

    private readonly Dictionary<string, int> _timeouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _refused = new(StringComparer.OrdinalIgnoreCase);

    public bool Allows(string module, ReadOnlySpan<byte> request) =>
        _timeouts.GetValueOrDefault(module) < TimeoutsAllowed
        && !_refused.Contains(Key(module, request))
        && (request.IsEmpty || !_refused.Contains(Key(module, request[..1])));

    public void Answered(string module)
    {
        if (_timeouts.GetValueOrDefault(module) < TimeoutsAllowed)
        {
            _timeouts.Remove(module);
        }
    }

    public void TimedOut(string module) => _timeouts[module] = _timeouts.GetValueOrDefault(module) + 1;

    public void Refused(string module, ReadOnlySpan<byte> request, byte code)
    {
        // 11: the module does not have the service at all. 12, 31, 33, 34: it will not answer this question.
        if (code == 0x11 && !request.IsEmpty)
        {
            _refused.Add(Key(module, request[..1]));
        }
        else if (code is 0x12 or 0x31 or 0x33 or 0x34)
        {
            _refused.Add(Key(module, request));
        }
    }

    private static string Key(string module, ReadOnlySpan<byte> request) => $"{module} {Convert.ToHexString(request)}";
}
