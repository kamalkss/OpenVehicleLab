using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.SensorCards;

/// <summary>Up to four graphs above each other. They share one time scale when that is honest, and never a value scale.</summary>
/// <param name="Note">What to know before comparing them, or null.</param>
public sealed record SensorComparison(ImmutableArray<SignalChartProjection> Graphs, string? Note)
{
    public const int Most = 4;

    public static SensorComparison Build(IReadOnlyList<SensorCard> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cards.Count, Most);

        int[] drawn = [.. Enumerable.Range(0, cards.Count).Where(i => cards[i].WhyNoGraph is null)];
        SignalChartProjection[] graphs = [.. cards.Select(static c => c.Graph)];
        string? note = drawn.Length == 1 && graphs[drawn[0]].AvailableClockSegments.Length is > 1 and var parts && cards[drawn[0]].GraphOfPart is not null
            ? $"The recording has {parts} separate parts for this sensor. The graph shows the one with the most values."
            : null;
        if (drawn.Length > 1)
        {
            if (SamePart(cards, drawn) is { } same)
            {
                double from = same.Min(static g => g.MinTime);
                double to = same.Max(static g => g.MaxTime);
                for (int i = 0; i < drawn.Length; i++)
                {
                    graphs[drawn[i]] = same[i] with { MinTime = from, MaxTime = to };
                }
            }
            else
            {
                note = "These values come from different parts of the recording, so the graphs do not line up in time.";
            }
        }

        return new SensorComparison([.. graphs.Select((graph, i) => ForPeople(graph, cards[i]))], note);
    }

    /// <summary>The graphs of the one part of the recording that has every sensor and the most values, or null.</summary>
    private static SignalChartProjection[]? SamePart(IReadOnlyList<SensorCard> cards, int[] drawn)
    {
        SignalChartProjection first = cards[drawn[0]].Graph;
        if (drawn.Any(i => cards[i].GraphOfPart is null))
        {
            // Live values restart their own clock after a jump, so only values without a jump can be compared.
            return drawn.All(i => cards[i].Graph.AvailableClockSegments.Length == 1 && cards[i].Graph.SelectedClockSegmentId == first.SelectedClockSegmentId)
                ? [.. drawn.Select(i => cards[i].Graph)]
                : null;
        }

        return drawn.Select(i => (IEnumerable<int>)cards[i].Graph.AvailableClockSegments).Aggregate(static (all, next) => all.Intersect(next))
            .Select(part => drawn.Select(i => cards[i].GraphOfPart!(part)).ToArray())
            .Where(static graphs => graphs.All(static g => g.EmptyReason is null))
            .MaxBy(static graphs => graphs.Sum(static g => g.TotalValidPoints));
    }

    private static SignalChartProjection ForPeople(SignalChartProjection graph, SensorCard card) => graph with
    {
        DisplayName = card.FullName,
        ValueUnit = card.Unit,
        SegmentRuns = [.. graph.SegmentRuns.Select(run => new SignalChartSegmentRun([.. run.Points.Select(p => p with { Label = $"{Time(graph, p)} | {Number(p.Label)} {card.Unit}".TrimEnd() })]))],
        InvalidMarkers = [.. graph.InvalidMarkers.Select(p => p with { Label = $"{Time(graph, p)} | no usable value" })],
        EmptyReason = card.WhyNoGraph,
    };

    private static string Time(SignalChartProjection graph, SignalChartPoint point) => graph.TimeAxisUnit.StartsWith('s')
        ? string.Create(CultureInfo.InvariantCulture, $"{point.TimeCoordinate:0.#} s")
        : string.Create(CultureInfo.InvariantCulture, $"t={point.TimestampTicks}");

    /// <summary>The number exactly as it was recorded: the start of the last part of a label such as "Seg #1 | 3 s | 800 rpm (append=12)".</summary>
    private static string Number(string label) => label[(label.LastIndexOf('|') + 1)..].TrimStart().Split(' ')[0];
}
