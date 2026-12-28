namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. One typed read operation: a single service and a single parameter, never free-form bytes.
/// Constructing an operation grants nothing: the host plan validator and the responder-side check each decide
/// independently whether it may be issued. There is no transport behind this type.
/// </summary>
internal sealed record ActiveReadOperation(byte Service, byte Parameter, string SourceReference)
{
    /// <summary>Service 01 (current data) for one PID, with the catalogue reference retained as provenance.</summary>
    public static ActiveReadOperation Mode01(byte pid)
    {
        if (ObdCapabilityTracker.IsBitmapParameter(pid))
        {
            return new ActiveReadOperation(0x01, pid, $"SAE J1979 PID {pid:X2} (supported-PID bitmap)");
        }

        return ObdPidCatalog.TryGet(pid, out ObdPidDefinition? definition) && definition is not null
            ? new ActiveReadOperation(0x01, pid, definition.StandardReference)
            : new ActiveReadOperation(0x01, pid, $"SAE J1979 PID {pid:X2} (no verified definition)");
    }

    public override string ToString() => $"service 0x{Service:X2} PID 0x{Parameter:X2}";
}
