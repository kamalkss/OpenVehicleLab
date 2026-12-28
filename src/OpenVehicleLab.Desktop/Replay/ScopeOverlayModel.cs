using System.Globalization;
using System.IO;
using OpenVehicleLab.Core.Diagnostics.Scope;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop.Replay;

/// <summary>
/// An oscilloscope CSV beside the replay. The person places it on one clock of the recording with an offset; the app
/// never synchronizes the two by itself.
/// </summary>
public sealed class ScopeOverlayModel
{
    /// <summary>More rows than this around the playhead are not listed.</summary>
    public const int MaxListedRows = 200;

    private const decimal MaxOffsetSeconds = 86_400m;

    private ScopeCapture? _capture;

    public event EventHandler? Changed;

    public static string Limitation => ScopeSessionAligner.Limitation;

    public decimal OffsetSeconds { get; private set; }

    /// <summary>The clock of the recording that the offset was chosen for.</summary>
    public int? ClockSegmentId { get; private set; }

    public IReadOnlyList<ScopeChannelSummary> Channels { get; private set; } = [];

    public string StatusText { get; private set; } = "No oscilloscope capture is loaded.";

    public bool HasCapture => _capture is not null;

    public bool Load(string path, int clockSegmentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ScopeImportResult result = Read(path);
        _capture = result.Capture;
        ClockSegmentId = _capture is null ? null : clockSegmentId;
        Channels = _capture is null ? [] : [.. _capture.Channels.Select(Summarize)];
        StatusText = _capture is null
            ? result.Problem!
            : string.Create(CultureInfo.InvariantCulture, $"'{_capture.SourceName}': {_capture.Seconds.Length} rows, placed on clock segment {clockSegmentId}.");
        Announce();
        return _capture is not null;
    }

    /// <summary>Seconds added to the scope's own time, counted from the start of the recording's clock.</summary>
    public bool TrySetOffset(string typed, int clockSegmentId)
    {
        if (!decimal.TryParse(typed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture, out decimal offset) || Math.Abs(offset) > MaxOffsetSeconds)
        {
            StatusText = "The offset is a number of seconds from -86400 to 86400, with a dot for decimals.";
            Announce();
            return false;
        }

        OffsetSeconds = offset;
        ClockSegmentId = _capture is null ? null : clockSegmentId;
        StatusText = string.Create(CultureInfo.InvariantCulture, $"Offset {offset} s on clock segment {clockSegmentId}.");
        Announce();
        return true;
    }

    public void Clear()
    {
        (_capture, ClockSegmentId, Channels, OffsetSeconds) = (null, null, [], 0m);
        StatusText = "No oscilloscope capture is loaded.";
        Announce();
    }

    /// <summary>Why nothing is listed for this clock segment, or null.</summary>
    public string? Mismatch(int clockSegmentId) => ClockSegmentId is { } own && own != clockSegmentId
        ? string.Create(CultureInfo.InvariantCulture, $"The capture is placed on clock segment {own}, not on segment {clockSegmentId}. Apply the offset again to move it.")
        : null;

    /// <summary>The rows within one second of a moment of the recording.</summary>
    public IReadOnlyList<ScopeAlignedRow> RowsAround(int clockSegmentId, long targetTicks, long ticksPerSecond)
    {
        if (_capture is not { } capture || Mismatch(clockSegmentId) is not null || ticksPerSecond <= 0)
        {
            return [];
        }

        ScopeWindow window = ScopeSessionAligner.Extract(
            capture, new ScopeAlignment(clockSegmentId, ticksPerSecond, OffsetSeconds), targetTicks, secondsBefore: 1m, secondsAfter: 1m);
        int closest = 0;
        for (int i = 1; i < window.Rows.Length; i++)
        {
            closest = Math.Abs(window.Rows[i].SessionTicks - targetTicks) < Math.Abs(window.Rows[closest].SessionTicks - targetTicks) ? i : closest;
        }

        int start = Math.Clamp(closest - (MaxListedRows / 2), 0, Math.Max(0, window.Rows.Length - MaxListedRows));
        return [.. window.Rows.Skip(start).Take(MaxListedRows).Select(row => new ScopeAlignedRow(
            string.Create(CultureInfo.InvariantCulture, $"{(decimal)row.SessionTicks / ticksPerSecond:0.######} s"),
            string.Create(CultureInfo.InvariantCulture, $"{row.ScopeSeconds:0.#########} s"),
            string.Join("   ", row.Samples.Select((sample, i) => $"{capture.Channels[i].Name} {Text(sample, capture.Channels[i].Unit)}"))))];
    }

    private static string Text(ScopeSample sample, string unit) => sample is { Validity: SampleValidity.Valid, Value: { } value }
        ? string.Create(CultureInfo.InvariantCulture, $"{value} {unit}")
        : sample.Validity.ToString();

    private static ScopeChannelSummary Summarize(ScopeChannel channel)
    {
        ScopeSample[] valid = [.. channel.Samples.Where(static s => s is { Validity: SampleValidity.Valid, Value: not null })];
        string Extreme(Func<IEnumerable<decimal>, decimal> pick) => valid.Length == 0 ? "-"
            : string.Create(CultureInfo.InvariantCulture, $"{pick(valid.Select(static s => s.Value!.Value))} {channel.Unit}");
        return new(
            channel.Name, Extreme(Enumerable.Min), Extreme(Enumerable.Max), valid.Length,
            channel.Samples.Count(static s => s.Validity == SampleValidity.Invalid),
            channel.Samples.Count(static s => s.Validity == SampleValidity.Missing));
    }

    // Untrusted and possibly huge: no more than the importer accepts is ever read into memory.
    private static ScopeImportResult Read(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            if (stream.Length > ScopeCsvImporter.MaxFileBytes)
            {
                return new(null, "The file is larger than 8 MiB.");
            }

            byte[] bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return ScopeCsvImporter.Parse(bytes, Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new(null, "The file could not be read.");
        }
    }

    private void Announce() => Changed?.Invoke(this, EventArgs.Empty);
}
