using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenVehicleLab.Core.Diagnostics.SensorCards;

namespace OpenVehicleLab.Desktop.Sensors;

/// <summary>One sensor on the page. New values change it in place. It has no colour for good or bad: the app does not know that.</summary>
internal sealed class SensorCardView : UserControl
{
    private const string Star = "M8,1 L10.2,5.6 L15,6.2 L11.4,9.6 L12.4,14.5 L8,12 L3.6,14.5 L4.6,9.6 L1,6.2 L5.8,5.6 Z";
    private readonly TextBlock _name = Words(true);
    private readonly TextBlock _module = Words(false, "Muted");
    private readonly TextBlock _value = Words(true);
    private readonly TextBlock _range = Words(false, "Muted");
    private readonly TextBlock _note = Words(false, "Muted");
    private readonly SensorSparkline _line = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly System.Windows.Shapes.Path _star = new()
    {
        Data = System.Windows.Media.Geometry.Parse(Star), StrokeThickness = 1.2, Width = 18, Height = 18, Stretch = System.Windows.Media.Stretch.Uniform,
    };

    public SensorCardView()
    {
        SetResourceReference(ForegroundProperty, "Ink");
        Margin = new Thickness(0, 0, 10, 10);
        var words = new StackPanel();
        foreach (UIElement part in new UIElement[] { _name, _module, _value, _range, _note, _line })
        {
            words.Children.Add(part);
        }

        OpenButton.SetResourceReference(StyleProperty, "CardButton");
        OpenButton.Content = words;
        FavouriteButton.SetResourceReference(StyleProperty, "StarToggle");
        FavouriteButton.Content = _star;
        _star.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Ink");
        var bottom = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
        DockPanel.SetDock(FavouriteButton, Dock.Right);
        bottom.Children.Add(FavouriteButton);
        bottom.Children.Add(CompareBox);
        var body = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        body.Children.Add(bottom);
        body.Children.Add(OpenButton);
        var frame = new Border { Child = body };
        frame.SetResourceReference(StyleProperty, "Card");
        Content = frame;
    }

    internal SensorCard Card { get; private set; } = null!;

    internal Button OpenButton { get; } = new() { VerticalContentAlignment = VerticalAlignment.Top, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    internal ToggleButton FavouriteButton { get; } = new();

    internal CheckBox CompareBox { get; } = new() { Content = "Compare", VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Everything a person can read on the card.</summary>
    internal string Text => string.Join(Environment.NewLine, new[] { _name, _module, _value, _range, _note }.Where(static t => t.Visibility == Visibility.Visible).Select(static t => t.Text));

    internal void Show(SensorCard card, bool favourite, bool compared, bool mayCompare)
    {
        Width = FontSize * 19;
        Card = card;
        _name.Text = card.Name;
        Put(_module, card.Module);
        Put(_value, card.Value is null ? null : card.ValueWithUnit);
        // A long state in words is read as a sentence, not as a big number.
        _value.FontSize = card.ValueWithUnit.Length > 14 ? FontSize : FontSize * 1.7;
        Put(_range, card.Lowest is null ? null : $"Lowest {card.Lowest} · Highest {card.Highest}");
        Put(_note, string.Join(" ", new[] { card.WhyNoValue, card.Note, card.Age }.OfType<string>()) is { Length: > 0 } note ? note : null);
        _line.Graph = card.WhyNoGraph is null ? card.Graph : null;
        _line.Visibility = card.WhyNoGraph is null ? Visibility.Visible : Visibility.Collapsed;

        FavouriteButton.IsChecked = favourite;
        FavouriteButton.ToolTip = favourite ? "Remove from your favourites for this car" : "Add to your favourites for this car";
        if (favourite)
        {
            _star.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Ink");
        }
        else
        {
            _star.Fill = System.Windows.Media.Brushes.Transparent;
        }

        CompareBox.IsChecked = compared;
        CompareBox.IsEnabled = compared || mayCompare;
        CompareBox.Visibility = card.WhyNoGraph is null ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(OpenButton, $"{card.FullName}: {card.ValueWithUnit}. Open");
        AutomationProperties.SetName(FavouriteButton, $"Favourite: {card.FullName}");
        AutomationProperties.SetName(CompareBox, $"Compare: {card.FullName}");
    }

    private static void Put(TextBlock block, string? text)
    {
        block.Text = text ?? string.Empty;
        block.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock Words(bool bold, string? color = null)
    {
        var words = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        if (color is not null)
        {
            words.SetResourceReference(TextBlock.ForegroundProperty, color);
        }

        return words;
    }
}
