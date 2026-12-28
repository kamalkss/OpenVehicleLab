using System.Collections.Frozen;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. A closed set of (service, parameter) pairs. The host plan validator and the synthetic responder
/// each hold their own instance, so a gap in one list is still caught by the other.
/// </summary>
internal sealed class ActiveReadAllowlist
{
    private readonly FrozenSet<(byte Service, byte Parameter)> _entries;

    public ActiveReadAllowlist(string name, IEnumerable<(byte Service, byte Parameter)> entries)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(entries);
        Name = name;
        _entries = entries.ToFrozenSet();
    }

    /// <summary>Label used in refusal reasons so a refusal names the list that refused.</summary>
    public string Name { get; }

    public bool Allows(ActiveReadOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return _entries.Contains((operation.Service, operation.Parameter));
    }

    /// <summary>Discovery bitmap 0100, coolant temperature 0105 and engine speed 010C: single-frame Service 01 reads only.</summary>
    public static ActiveReadAllowlist SingleFrameMode01(string name) =>
        new(name, [(0x01, 0x00), (0x01, 0x05), (0x01, 0x0C)]);
}
