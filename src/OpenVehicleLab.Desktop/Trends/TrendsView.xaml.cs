using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop.Trends;

/// <summary>Draws the trends of the model: pills, cards and a chart with the Diary repairs as upright lines.</summary>
internal partial class TrendsView : UserControl
{
    private const double Left = 56;
    private const double Right = 16;
    private const double Top = 34;
    private const double Bottom = 28;
    private const double DotSize = 12;

    public TrendsView()
    {
        InitializeComponent();
        foreach (TrendMetricChoice choice in TrendMetricChoice.All)
        {
            var pill = new RadioButton { Content = choice.Name, Margin = new Thickness(0, 0, 14, 4), IsChecked = choice.Name == Model.ChoiceName };
            pill.Checked += (_, _) =>
            {
                Model.Select(choice.Name);
                Redraw();
            };
            Pills.Children.Add(pill);
        }

        Redraw();
    }

    public TrendsViewModel Model { get; } = new();

    public Action<SessionReference>? OpenRecording { get; set; }

    public void Redraw() => DrawAt(Plot.ActualWidth, Plot.ActualHeight);

    /// <summary>Shows the texts of the model and draws the chart for a plot of this size.</summary>
    public void DrawAt(double width, double height)
    {
        Earliest.Text = Model.EarliestText;
        Latest.Text = Model.LatestText;
        Count.Text = Model.CountText;
        Excluded.Text = Model.ExcludedText;
        ExcludedCard.Visibility = Model.ExcludedText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = Model.StatusText;
        Note.Text = Model.NoteText;
        foreach (RadioButton pill in Pills.Children)
        {
            pill.IsChecked = (string)pill.Content == Model.ChoiceName;
        }

        Plot.Children.Clear();
        Legend.Children.Clear();
        double wide = width - Left - Right;
        double tall = height - Top - Bottom;
        if (wide <= 0 || tall <= 0)
        {
            return;
        }

        if (Model.Points.Count == 0)
        {
            Write("No recording has this value.", Left, Top);
            return;
        }

        double X(double share) => Left + (share * wide);
        double Y(double share) => Top + ((1 - share) * tall);
        Write(Model.HighText, 6, Y(1) - 8);
        Write(Model.LowText, 6, Y(Model.HighText.Length > 0 ? 0 : 0.5) - 8);
        Write(Model.FirstDateText, Left, height - Bottom + 6);
        Write(Model.LastDateText, width - Right - 70, height - Bottom + 6);

        int row = 0;
        foreach (TrendChartPin pin in Model.Pins)
        {
            var line = new Line { X1 = X(pin.X), X2 = X(pin.X), Y1 = 16, Y2 = height - Bottom, StrokeThickness = 1.5, StrokeDashArray = [4, 3] };
            line.SetResourceReference(Shape.StrokeProperty, "Muted");
            Plot.Children.Add(line);
            // Labels of near days take turns in height, and stay inside the chart.
            Write(pin.Label, Math.Min(X(pin.X) + 3, Math.Max(Left, width - 190)), 2 + (row++ % 2 * 14), 180);
        }

        int tone = 0;
        var tones = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var series in Model.Points.GroupBy(static p => p.Line).OrderBy(static g => g.Key, StringComparer.Ordinal))
        {
            string brush = tones[series.Key] = $"Series{(tone++ % 4) + 1}";
            var joined = new Polyline { StrokeThickness = 2, Points = [.. series.Select(p => new Point(X(p.X), Y(p.Y)))] };
            joined.SetResourceReference(Shape.StrokeProperty, brush);
            Plot.Children.Add(joined);
            var name = new TextBlock { Text = $"● {series.Key}", Margin = new Thickness(0, 0, 12, 0), FontSize = 12 };
            name.SetResourceReference(TextBlock.ForegroundProperty, brush);
            Legend.Children.Add(name);
        }

        foreach (TrendChartPoint point in Model.Points)
        {
            var dot = new Button
            {
                Width = DotSize,
                Height = DotSize,
                MinWidth = 0,
                MinHeight = 0,
                ToolTip = point.Tip,
                Template = (ControlTemplate)Resources["Dot"],
            };
            dot.SetResourceReference(BorderBrushProperty, tones[point.Line]);
            // A recording that was only partly analysed is drawn hollow.
            dot.SetResourceReference(BackgroundProperty, point.IsPartial ? "Surface" : tones[point.Line]);
            AutomationProperties.SetName(dot, point.Tip);
            dot.Click += (_, _) =>
            {
                if (Model.SessionFor(point.SessionId) is { } reference)
                {
                    OpenRecording?.Invoke(reference);
                }
            };
            Canvas.SetLeft(dot, X(point.X) - (DotSize / 2));
            Canvas.SetTop(dot, Y(point.Y) - (DotSize / 2));
            Plot.Children.Add(dot);
        }
    }

    private void Write(string text, double x, double y, double most = double.PositiveInfinity)
    {
        var block = new TextBlock { Text = text, FontSize = 11, MaxWidth = most, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = text };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        Plot.Children.Add(block);
    }

    private void PlotSizeChanged(object sender, SizeChangedEventArgs e) => DrawAt(e.NewSize.Width, e.NewSize.Height);
}
