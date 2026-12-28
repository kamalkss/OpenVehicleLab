using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Can;

/// <summary>The by-ID view of a loaded recording at one position. Moving the position shows what was known at that frame.</summary>
public sealed class CanByIdModel
{
    private readonly CanIdTable _table = new();
    private readonly Dictionary<int, long> _frequencies = [];
    private readonly Dictionary<CanIdKey, long> _totals = [];
    private CanFrameProjection? _projection;

    /// <summary>Stored frame records in the part of the recording that is loaded.</summary>
    public int RowCount => _projection?.Rows.Count ?? 0;

    /// <summary>How many of them the view has taken in, from 1, or 0 when there are none.</summary>
    public int Position { get; private set; }

    public IReadOnlyList<CanIdRow> Rows { get; private set; } = [];

    public string PositionText { get; private set; } = string.Empty;

    /// <summary>Shows a recording at its end, or nothing.</summary>
    public void Load(CanFrameProjection? projection)
    {
        _projection = projection;
        _frequencies.Clear();
        _totals.Clear();
        _table.Clear();
        _table.HasGaps = projection?.Summary.GapRecordCount > 0;
        Position = 0;
        foreach (CanFrameKeySummary key in projection?.Summary.Keys ?? [])
        {
            _frequencies[key.Key.SegmentId] = key.TickFrequencyHz;
            if (key.Key.FrameType == CanFrameType.Data)
            {
                var id = new CanIdKey(key.Key.BusId, key.Key.CanId, key.Key.IsExtended);
                _totals[id] = _totals.GetValueOrDefault(id) + key.FrameCount;
            }
        }

        Apply(RowCount);
    }

    /// <summary>Moves to a position from 1 to <see cref="RowCount"/>. Returns false when nothing changed.</summary>
    public bool MoveTo(int position)
    {
        int target = Math.Clamp(position, Math.Min(1, RowCount), RowCount);
        if (target == Position)
        {
            return false;
        }

        if (target < Position)
        {
            _table.Clear();
            Position = 0;
        }

        Apply(target);
        return true;
    }

    private void Apply(int target)
    {
        for (; Position < target; Position++)
        {
            CanFrameRow row = _projection!.Rows[Position];
            if (row.Envelope is { } frame)
            {
                _table.Add(frame, row.SegmentId, row.Ticks, _frequencies.GetValueOrDefault(row.SegmentId));
            }
            else
            {
                _table.AddUnreadable();
            }
        }

        Rows = [.. _table.Rows().Select(r => r with { TotalCount = _totals.GetValueOrDefault(r.Key) })];
        PositionText = Describe();
    }

    private string Describe()
    {
        if (_projection is null || Position == 0)
        {
            return "No frames.";
        }

        CanFrameRow row = _projection.Rows[Position - 1];
        long total = _projection.Rows.Count + _projection.Summary.RowsNotRetained;
        string text = string.Create(
            CultureInfo.InvariantCulture,
            $"At frame record {_projection.FirstRow + Position} of {total}, append index {row.AppendIndex}: {row.Key?.IdText ?? "not a readable frame"}");
        if (_projection.FirstRow > 0)
        {
            text += string.Create(CultureInfo.InvariantCulture, $" | counts start at record {_projection.FirstRow + 1}");
        }

        return _table.FramesBeyondLimit > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{text} | {_table.FramesBeyondLimit} frames of more than {CanIdTable.DefaultMaxIds} identifiers not shown")
            : text;
    }
}
