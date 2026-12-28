namespace OpenVehicleLab.Desktop.Controls.Chrome;

/// <summary>One choice in a <see cref="SlidingSegmentedBar"/>. A locked segment can never be selected.</summary>
internal sealed record SegmentItem(
    string Label, bool IsEnabled = true, string? ToolTip = null, bool IsLocked = false, string? AutomationName = null)
{
    public bool IsSelectable => IsEnabled && !IsLocked;
}
