using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.SensorCards;
using OpenVehicleLab.Desktop.Controls.Charts;

namespace OpenVehicleLab.Desktop.Sensors;

/// <summary>One to four sensors with large graphs, each with its own value scale, and what each sensor means.</summary>
internal sealed class SensorDetailView : StackPanel
{
    private readonly TextBlock _note = Words("Muted");
    private readonly List<Part> _parts = [];

    /// <param name="meaning">What a sensor means, in words.</param>
    /// <param name="showDetails">Opens the technical table. Null when there is none.</param>
    public SensorDetailView(IReadOnlyList<SensorCard> cards, Func<string, string> meaning, Action<SensorCard>? showDetails)
    {
        bool alone = cards.Count == 1; // Several graphs are kept low, so that two of them are in view together.
        _note.Margin = new Thickness(0, 0, 0, 8);
        Children.Add(_note);
        foreach (SensorCard card in cards)
        {
            TextBlock heading = Words();
            heading.SetResourceReference(StyleProperty, "SectionTitle");
            heading.Text = card.FullName;
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            var part = new Part(card.Key, Words(), Words("Muted"), new TelemetryChartControl { Height = alone ? 280 : 130, Margin = new Thickness(0, alone ? 6 : 2, 0, 0) });
            var body = new StackPanel();
            foreach (UIElement element in new UIElement[] { heading, part.Value, part.Why, part.Chart })
            {
                body.Children.Add(element);
            }

            TextBlock words = Words();
            words.Text = meaning(card.SignalId);
            var more = new StackPanel { Margin = new Thickness(4, 4, 0, 0) };
            more.Children.Add(words);
            var explain = new Expander { Header = "What does this mean?", Content = more, IsExpanded = alone, Margin = new Thickness(0, alone ? 8 : 2, 0, 0) };
            explain.SetResourceReference(Control.ForegroundProperty, "Ink");
            AutomationProperties.SetName(explain, $"What does this mean? {card.FullName}");
            body.Children.Add(explain);
            if (showDetails is not null)
            {
                var details = new Button { Content = "Show details", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
                AutomationProperties.SetName(details, $"Show details: {card.FullName}");
                details.Click += (_, _) => showDetails(card);
                (alone ? body : more).Children.Add(details);
            }

            var frame = new Border { Child = body };
            frame.SetResourceReference(StyleProperty, "Card");
            frame.Margin = new Thickness(0, 0, 0, alone ? 10 : 6);
            if (!alone)
            {
                frame.Padding = new Thickness(12, 6, 12, 6);
            }

            Children.Add(frame);
            _parts.Add(part);
        }

        Update(cards);
    }

    public IEnumerable<string> Keys => _parts.Select(static p => p.Key);

    /// <summary>New values of the same sensors.</summary>
    public void Update(IReadOnlyList<SensorCard> cards)
    {
        SensorComparison comparison = SensorComparison.Build(cards);
        _note.Text = comparison.Note ?? string.Empty;
        _note.Visibility = Shown(comparison.Note is not null);
        for (int i = 0; i < cards.Count; i++)
        {
            SensorCard card = cards[i];
            Part part = _parts[i];
            part.Value.Text = card.Lowest is null ? card.ValueWithUnit : $"{card.ValueWithUnit} · Lowest {card.Lowest} · Highest {card.Highest}";
            part.Why.Text = string.Join(" ", new[] { card.WhyNoValue, card.Note, card.WhyNoGraph, card.Age }.OfType<string>());
            part.Why.Visibility = Shown(part.Why.Text.Length > 0);
            part.Chart.Visibility = Shown(card.WhyNoGraph is null);

            // A redraw ends the look at one value, so it is only done when something was added.
            SignalChartProjection graph = comparison.Graphs[i];
            if (part.Chart.SingleProjection is not { } before || Size(before) != Size(graph))
            {
                part.Chart.SingleProjection = graph;
            }
        }
    }

    private static (int Values, int Bad, double From, double To, int? Part) Size(SignalChartProjection graph) =>
        (graph.TotalValidPoints, graph.InvalidMarkers.Length, graph.MinTime, graph.MaxTime, graph.SelectedClockSegmentId);

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private static TextBlock Words(string? color = null)
    {
        var words = new TextBlock { TextWrapping = TextWrapping.Wrap };
        if (color is not null)
        {
            words.SetResourceReference(TextBlock.ForegroundProperty, color);
        }

        return words;
    }

    private sealed record Part(string Key, TextBlock Value, TextBlock Why, TelemetryChartControl Chart);
}
