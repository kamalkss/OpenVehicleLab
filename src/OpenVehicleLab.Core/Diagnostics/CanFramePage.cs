namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>One bounded page of retained frame rows, in ascending append order.</summary>
public sealed record CanFramePage(int Offset, int TotalRows, IReadOnlyList<CanFrameRow> Rows)
{
    public bool HasMore => Offset + Rows.Count < TotalRows;
}
