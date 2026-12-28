using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenVehicleLab.Core.Diagnostics.Schematics;

namespace OpenVehicleLab.Desktop.Schematics;

/// <summary>Draws what the model holds. It decides nothing about a recording.</summary>
public partial class VisualSystemMapView : UserControl
{
    private readonly Dictionary<SchematicSystemKind, Button> _systems = [];
    private readonly Dictionary<string, Button> _nodes = new(StringComparer.Ordinal);

    public VisualSystemMapView()
    {
        InitializeComponent();
        foreach (SchematicSystemKind kind in Enum.GetValues<SchematicSystemKind>())
        {
            var button = new Button { Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(12, 5, 12, 5) };
            button.Click += (_, _) => Model.Show(kind);
            _systems.Add(kind, button);
            SystemBar.Children.Add(button);
        }

        foreach (SchematicNodeState state in Enum.GetValues<SchematicNodeState>())
        {
            (string fill, string line) = SchematicStateWords.Brushes(state);
            var swatch = new Border { Width = 14, Height = 14, BorderThickness = new Thickness(1.5), Margin = new Thickness(0, 0, 5, 0) };
            swatch.SetResourceReference(Border.BackgroundProperty, fill);
            swatch.SetResourceReference(Border.BorderBrushProperty, line);
            var entry = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 2) };
            entry.Children.Add(swatch);
            entry.Children.Add(new TextBlock { Text = SchematicStateWords.Label(state), FontSize = 12 });
            Legend.Children.Add(entry);
        }

        Model.Changed += (_, _) => Render();
    }

    public VisualSystemMapModel Model { get; } = new();

    /// <summary>Opens the guide with this id.</summary>
    internal Action<string>? WikiWanted { get; set; }

    /// <summary>Pins these signals in Replay and goes there.</summary>
    internal Action<IReadOnlyList<string>>? PlotWanted { get; set; }

    internal Button SystemButton(SchematicSystemKind kind) => _systems[kind];

    /// <summary>Null when the shown picture has no such part.</summary>
    internal Button? NodeButton(string nodeId) => _nodes.GetValueOrDefault(nodeId);

    private void Render()
    {
        foreach ((SchematicSystemKind kind, Button button) in _systems)
        {
            button.Content = Model.Badge(kind);
            button.SetResourceReference(StyleProperty, kind == Model.SelectedKind ? "SegmentOn" : "Segment");
        }

        EmptyText.Visibility = Model.HasRecording ? Visibility.Collapsed : Visibility.Visible;
        if (Model.Diagram is { } diagram)
        {
            Draw(diagram);
        }

        ShowInspector();
    }

    private void Draw(SchematicDiagram diagram)
    {
        // A part that had the keyboard keeps it after the picture is drawn again.
        string? focused = _nodes.FirstOrDefault(n => n.Value.IsKeyboardFocused).Key;
        SubtitleText.Text = diagram.Subtitle;
        SummaryText.Text = diagram.SummaryLine;
        Drawing.Width = diagram.CanvasWidth;
        Drawing.Height = diagram.CanvasHeight;
        Drawing.Children.Clear();
        _nodes.Clear();

        var places = diagram.Nodes.ToDictionary(static n => n.NodeId, static n => new Rect(n.X, n.Y, n.Width, n.Height), StringComparer.Ordinal);
        foreach (SchematicEdge edge in diagram.Edges)
        {
            DrawEdge(places[edge.FromNodeId], places[edge.ToNodeId], edge);
        }

        foreach (SchematicNode node in diagram.Nodes)
        {
            Button card = Card(node);
            Canvas.SetLeft(card, node.X);
            Canvas.SetTop(card, node.Y);
            _nodes.Add(node.NodeId, card);
            Drawing.Children.Add(card);
        }

        if (focused is not null)
        {
            NodeButton(focused)?.Focus();
        }
    }

    private Button Card(SchematicNode node)
    {
        (string fill, string line) = SchematicStateWords.Brushes(node.State);
        var words = new StackPanel();
        words.Children.Add(new TextBlock { Text = node.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        words.Children.Add(new TextBlock { Text = SchematicStateWords.Label(node.State), FontSize = 11, FontWeight = FontWeights.Bold });
        var live = new TextBlock { Text = node.LiveSummary, FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxHeight = 45, TextTrimming = TextTrimming.CharacterEllipsis };
        live.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        words.Children.Add(live);

        var card = new Button
        {
            Width = node.Width,
            Height = node.Height,
            Content = words,
            ToolTip = $"{node.Title}: {node.LiveSummary}",
        };
        card.Style = (Style)Resources["NodeCard"];
        card.SetResourceReference(Control.BackgroundProperty, fill);
        card.SetResourceReference(Control.BorderBrushProperty, line);
        if (node.NodeId == Model.SelectedNode?.NodeId)
        {
            card.BorderThickness = new Thickness(3.5);
        }

        AutomationProperties.SetName(card, $"{node.Title}, {SchematicStateWords.Label(node.State)}");
        card.Click += (_, _) => Model.Select(node.NodeId);
        return card;
    }

    /// <summary>A pipe with right angles from one part to the next, with its arrow and its word.</summary>
    private void DrawEdge(Rect from, Rect to, SchematicEdge edge)
    {
        Point[] path;
        if (to.Left >= from.Right)
        {
            double mid = to.Left - 17;
            path = [new(from.Right, Middle(from).Y), new(mid, Middle(from).Y), new(mid, Middle(to).Y), new(to.Left, Middle(to).Y)];
        }
        else if (to.Top >= from.Bottom || to.Bottom <= from.Top)
        {
            bool down = to.Top >= from.Bottom;
            double start = down ? from.Bottom : from.Top;
            double end = down ? to.Top : to.Bottom;
            double mid = down ? end - 17 : end + 17;
            path = [new(Middle(from).X, start), new(Middle(from).X, mid), new(Middle(to).X, mid), new(Middle(to).X, end)];
        }
        else
        {
            path = [new(from.Left, Middle(from).Y), new(to.Right, Middle(to).Y)];
        }

        string brush = edge.IsHighlighted ? "Caution" : "Line";
        var pipe = new Polyline { Points = [.. path], StrokeThickness = edge.IsHighlighted ? 3 : 2, StrokeLineJoin = PenLineJoin.Round };
        pipe.SetResourceReference(Shape.StrokeProperty, brush);
        Drawing.Children.Add(pipe);

        Point tip = path[^1];
        Vector along = tip - path[^2];
        if (along.Length > 0)
        {
            along.Normalize();
            var across = new Vector(-along.Y, along.X);
            var head = new Polygon { Points = [tip, tip - (along * 9) + (across * 5), tip - (along * 9) - (across * 5)] };
            head.SetResourceReference(Shape.FillProperty, brush);
            Drawing.Children.Add(head);
        }

        // The word stands where the pipe leaves its part: several pipes may end on the same one.
        var word = new TextBlock { Text = edge.FlowLabel, FontSize = 10 };
        word.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        word.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Vector leaving = path[1] - path[0];
        bool upright = Math.Abs(leaving.Y) > Math.Abs(leaving.X);
        double left = upright ? path[0].X + 4 : leaving.X < 0 ? path[0].X - word.DesiredSize.Width - 4 : path[0].X + 4;
        double top = upright && leaving.Y > 0 ? path[0].Y + 1 : path[0].Y - word.DesiredSize.Height - 1;
        Canvas.SetLeft(word, left);
        Canvas.SetTop(word, top);
        Drawing.Children.Add(word);
    }

    private static Point Middle(Rect r) => new(r.Left + (r.Width / 2), r.Top + (r.Height / 2));

    private void ShowInspector()
    {
        SchematicInspector? part = Model.Inspector;
        TitleText.Text = part?.Title ?? "Choose a part";
        PartSubtitleText.Text = part?.Subtitle ?? "Click a part of the picture to see what the recording shows of it.";
        StatusText.Text = part?.Status ?? string.Empty;
        OriginText.Text = part?.DataOrigin ?? string.Empty;
        OriginBadge.Visibility = part is null ? Visibility.Collapsed : Visibility.Visible;
        LiveText.Text = part?.LiveSummary ?? string.Empty;
        DetailText.Text = part?.Detail ?? string.Empty;
        WikiButton.IsEnabled = part is not null;
        PlotButton.IsEnabled = part is { PlotSignalIds.IsEmpty: false };
    }

    private void WikiClicked(object sender, RoutedEventArgs e)
    {
        if (Model.Inspector is { } part)
        {
            WikiWanted?.Invoke(part.WikiTopicId);
        }
    }

    private void PlotClicked(object sender, RoutedEventArgs e)
    {
        if (Model.Inspector is { } part)
        {
            PlotWanted?.Invoke(part.PlotSignalIds);
        }
    }
}
