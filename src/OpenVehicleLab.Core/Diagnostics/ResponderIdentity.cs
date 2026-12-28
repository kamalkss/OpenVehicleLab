namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Identity of one responder on the adapter conversation (T08 / N11). Normalised upper-case (e.g. "7E8").
/// Evidence without a known responder uses <see cref="Unknown"/> and is never promoted to a named ECU (spec 6.1.3).
/// </summary>
public readonly record struct ResponderId
{
    public const string UnknownValue = "(unknown ECU)";

    public ResponderId(string? value)
    {
        Value = string.IsNullOrWhiteSpace(value) ? UnknownValue : value.Trim().ToUpperInvariant();
    }

    public string Value { get; }

    public bool IsUnknown => Value == UnknownValue;

    public static ResponderId Unknown { get; } = new(null);

    public override string ToString() => Value;
}

/// <summary>
/// Channel identity for one signal from one responder, independent of any session (T08 / spec 6.2).
/// </summary>
public readonly record struct SignalChannelId(byte Service, byte? Parameter, string SignalId, ResponderId Responder);
