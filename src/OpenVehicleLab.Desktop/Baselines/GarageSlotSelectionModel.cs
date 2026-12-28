using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Baselines;

/// <summary>
/// The optional label that tells two cars of one model apart. It is checked on every edit, so that a vehicle number is
/// refused before anything can store it.
/// </summary>
public sealed class GarageSlotSelectionModel
{
    public const string Caption = "Car label (local, never a VIN)";

    public event EventHandler? Changed;

    /// <summary>Null when there is no label, and when what was typed may not be used.</summary>
    public string? SlotId { get; private set; }

    /// <summary>Why what was typed may not be used, or null.</summary>
    public string? Problem { get; private set; }

    /// <returns>False when the label is refused.</returns>
    public bool Edit(string? typed)
    {
        string? slot = string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();
        Problem = GarageSlotValidator.Problem(slot);
        SlotId = Problem is null ? slot : null;
        Changed?.Invoke(this, EventArgs.Empty);
        return Problem is null;
    }
}
