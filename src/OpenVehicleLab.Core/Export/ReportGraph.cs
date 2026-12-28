using System.Globalization;
using System.Text;

namespace OpenVehicleLab.Core.Export;

/// <summary>One sensor over time as a small drawing. It never joins readings across a gap, and never hides a peak.</summary>
internal sealed class ReportGraph
{
    private const double Width = 480, Height = 170, Left = 64, Right = 12, Top = 12, Bottom = 26;
    private const int MaxPoints = 600;

    private readonly List<List<ReportReading>> _runs;
    private readonly double _start, _end, _lowest, _highest;
    private readonly int _count;

    private ReportGraph(List<List<ReportReading>> runs)
    {
        _runs = runs;
        _count = runs.Sum(static r => r.Count);
        _start = runs.Min(static r => r.Min(static p => p.Seconds!.Value));
        _end = runs.Max(static r => r.Max(static p => p.Seconds!.Value));
        _lowest = runs.Min(static r => r.Min(static p => p.Number!.Value));
        _highest = runs.Max(static r => r.Max(static p => p.Number!.Value));
    }

    /// <summary>Null when there are fewer than two usable readings at different times.</summary>
    /// <param name="readings">All readings of one sensor on one clock, in the order they were saved.</param>
    /// <param name="losses">Saved positions where readings were lost.</param>
    public static ReportGraph? Create(IReadOnlyList<ReportReading> readings, IReadOnlyList<long> losses)
    {
        var runs = new List<List<ReportReading>>();
        List<ReportReading>? run = null;
        long? previous = null;
        foreach (ReportReading reading in readings)
        {
            if (previous is { } before && reading.AppendIndex is { } now && losses.Any(loss => loss > before && loss < now))
            {
                run = null;
            }

            previous = reading.AppendIndex;
            if (reading.Number is null)
            {
                run = null;
                continue;
            }

            if (run is null)
            {
                runs.Add(run = []);
            }

            run.Add(reading);
        }

        if (runs.Count == 0)
        {
            return null;
        }

        var graph = new ReportGraph(runs);
        return graph._count > 1 && graph._end > graph._start ? graph : null;
    }

    /// <param name="marks">Marked moments on the same clock. Those outside the graph's time are not drawn.</param>
    /// <returns>Whether a mark was drawn.</returns>
    public bool Write(TextWriter output, string encodedLabel, IEnumerable<(double Seconds, string EncodedTitle)> marks)
    {
        // A flat line sits in the middle instead of on an edge.
        double margin = _highest > _lowest ? 0 : Math.Max(1, Math.Abs(_highest) * 0.1);
        double low = _lowest - margin, high = _highest + margin;
        double X(double seconds) => Left + ((seconds - _start) / (_end - _start) * (Width - Left - Right));
        double Y(double value) => Top + ((high - value) / (high - low) * (Height - Top - Bottom));

        output.WriteLine(Line($"<svg viewBox=\"0 0 {Width} {Height}\" role=\"img\" aria-label=\"{encodedLabel}\">"));
        foreach (double value in _highest > _lowest ? [high, (high + low) / 2, low] : new[] { _highest })
        {
            output.WriteLine(Line($"<line x1=\"{Left}\" x2=\"{Width - Right}\" y1=\"{Y(value):0.#}\" y2=\"{Y(value):0.#}\" stroke=\"#dbe2e4\" stroke-width=\"1\"/>"));
            output.WriteLine(Line($"<text x=\"{Left - 6}\" y=\"{Y(value) + 4:0.#}\" text-anchor=\"end\">{Label(value)}</text>"));
        }

        output.WriteLine(Line($"<text x=\"{Left}\" y=\"{Height - 8}\">{_start:0.#} s</text>"));
        output.WriteLine(Line($"<text x=\"{Width - Right}\" y=\"{Height - 8}\" text-anchor=\"end\">{_end:0.#} s</text>"));
        bool marked = false;
        foreach ((double seconds, string title) in marks.Where(m => m.Seconds >= _start && m.Seconds <= _end))
        {
            marked = true;
            output.WriteLine(Line($"<line x1=\"{X(seconds):0.##}\" x2=\"{X(seconds):0.##}\" y1=\"{Top}\" y2=\"{Height - Bottom}\" stroke=\"#7a8a90\" stroke-width=\"1\" stroke-dasharray=\"4 3\"><title>{title}</title></line>"));
        }

        bool reduced = _count > MaxPoints;
        foreach (List<ReportReading> run in _runs)
        {
            if (run.Count == 1)
            {
                output.WriteLine(Line($"<circle cx=\"{X(run[0].Seconds!.Value):0.##}\" cy=\"{Y(run[0].Number!.Value):0.##}\" r=\"2.5\" fill=\"#2a78d6\"/>"));
                continue;
            }

            var points = new StringBuilder();
            foreach (ReportReading reading in reduced ? Reduce(run) : run)
            {
                points.Append(CultureInfo.InvariantCulture, $"{X(reading.Seconds!.Value):0.##},{Y(reading.Number!.Value):0.##} ");
            }

            output.WriteLine($"<polyline points=\"{points.ToString().TrimEnd()}\" fill=\"none\" stroke=\"#2a78d6\" stroke-width=\"2\" stroke-linejoin=\"round\"/>");
        }

        output.WriteLine("</svg>");
        if (reduced)
        {
            output.WriteLine(Line($"<p class=\"muted\">{_count:N0} readings. The line shows the lowest and highest of each short interval.</p>"));
        }

        return marked;
    }

    /// <summary>Keeps the lowest and highest reading of each interval, in the order they came.</summary>
    private IEnumerable<ReportReading> Reduce(List<ReportReading> run)
    {
        int buckets = Math.Max(1, (int)((long)run.Count * (MaxPoints / 2) / _count));
        for (int bucket = 0; bucket < buckets; bucket++)
        {
            int from = (int)((long)run.Count * bucket / buckets), to = (int)((long)run.Count * (bucket + 1) / buckets);
            int low = from, high = from;
            for (int i = from + 1; i < to; i++)
            {
                low = run[i].Number < run[low].Number ? i : low;
                high = run[i].Number > run[high].Number ? i : high;
            }

            yield return run[Math.Min(low, high)];
            if (low != high)
            {
                yield return run[Math.Max(low, high)];
            }
        }
    }

    private static string Label(double value) => Math.Abs(value) >= 100
        ? value.ToString("0", CultureInfo.InvariantCulture)
        : value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Line(FormattableString text) => FormattableString.Invariant(text);
}
