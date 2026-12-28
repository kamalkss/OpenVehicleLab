using System.Collections.Immutable;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics.CheckUp;

namespace OpenVehicleLab.Desktop.CheckUp;

/// <summary>Shows a <see cref="CheckUpPage"/> as one page to read from top to bottom. It adds no words of its own about the car.</summary>
public sealed class CheckUpView : UserControl
{
    private readonly StackPanel _page = new() { MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 12, 14, 14) };
    private readonly ScrollViewer _scroll;

    public CheckUpView()
    {
        SetResourceReference(ForegroundProperty, "Ink");
        FontWeight = FontWeights.Normal; // The tab around it is semi-bold.
        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _page,
        };
        Content = _scroll;
        AutomationProperties.SetName(BackButton, "Back to the car page");
        BackButton.Click += (_, _) => BackWanted?.Invoke();
        ShowNothing();
    }

    /// <summary>Opens the technical details of an item.</summary>
    internal Action<CheckUpItem>? DetailsWanted { get; set; }

    internal Action? BackWanted { get; set; }

    /// <summary>Shown when the page was opened by the reading that just ended.</summary>
    internal Button BackButton { get; } = new()
    {
        Content = "Back to the car page",
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 0, 0, 10),
        Visibility = Visibility.Collapsed,
    };

    internal void ShowNothing()
    {
        Begin("No recording is open. Read a car, or open a recording from the list at the top of the window.");
    }

    internal void Show(CheckUpPage page)
    {
        Begin($"Source: {page.Source}. This page repeats what the car answered and what the app noticed. It is not a verdict on the car.");
        foreach (string caution in page.Cautions)
        {
            _page.Children.Add(Caution(caution));
        }

        // The same title can come from two modules, and a screen reader must tell the buttons apart.
        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (CheckUpSection section in page.Sections)
        {
            TextBlock heading = Words(section.Title);
            heading.SetResourceReference(StyleProperty, "ScreenTitle");
            heading.FontSize = Math.Max(16, FontSize * 1.2);
            heading.Margin = new Thickness(0, 14, 0, 6);
            AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
            _page.Children.Add(heading);
            if (section.Summary.Length > 0)
            {
                _page.Children.Add(Words(section.Summary));
            }

            foreach (CheckUpItem item in section.Items)
            {
                string name = item.Module is null ? item.Title : $"{item.Title}, {item.Module}";
                int count = used[name] = used.GetValueOrDefault(name) + 1;
                _page.Children.Add(Card(section, item, count == 1 ? name : $"{name}, {count}"));
            }
        }
    }

    private void Begin(string introduction)
    {
        _page.Children.Clear();
        _scroll.ScrollToTop();
        TextBlock title = Words("Check-up");
        title.SetResourceReference(StyleProperty, "ScreenTitle");
        title.FontSize = Math.Max(22, FontSize * 1.5);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        _page.Children.Add(title);
        _page.Children.Add(Words(introduction, "Muted", new Thickness(0, 2, 0, 10)));
        _page.Children.Add(BackButton);
    }

    private Border Card(CheckUpSection section, CheckUpItem item, string name)
    {
        var body = new StackPanel();
        TextBlock title = Words(item.Title);
        title.SetResourceReference(StyleProperty, "SectionTitle");
        body.Children.Add(title);
        string facts = string.Join(" · ", new[] { item.State, item.Module }.OfType<string>());
        if (facts.Length > 0)
        {
            body.Children.Add(Words(facts, "Muted"));
        }

        body.Children.Add(Words(item.Text, margin: new Thickness(0, 4, 0, 0)));
        if (item.Rows.Length > 0)
        {
            body.Children.Add(Rows(section, item.Rows));
        }

        if (item.Warning is not null)
        {
            body.Children.Add(Caution(item.Warning));
        }

        if (item.LookAtNext.Length > 0 || item.OtherExplanations.Length > 0)
        {
            var advice = new StackPanel { Margin = new Thickness(4, 4, 0, 0) };
            AddList(advice, null, item.LookAtNext);
            AddList(advice, "It could also be", item.OtherExplanations);
            var next = new Expander
            {
                Header = "What to look at next",
                Content = advice,
                IsExpanded = item.Tone == CheckUpTone.Attention,
                Margin = new Thickness(0, 8, 0, 0),
            };
            next.SetResourceReference(ForegroundProperty, "Ink");
            AutomationProperties.SetName(next, $"What to look at next: {name}");
            body.Children.Add(next);
        }

        if (item.Place != CheckUpPlace.None)
        {
            var details = new Button { Content = "Show details", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            AutomationProperties.SetName(details, $"Show details: {name}");
            details.Click += (_, _) => DetailsWanted?.Invoke(item);
            body.Children.Add(details);
        }

        var card = new Border { Child = body, Margin = new Thickness(0, 6, 0, 4) };
        card.SetResourceReference(StyleProperty, "Card");
        if (item.Tone == CheckUpTone.Attention)
        {
            card.BorderThickness = new Thickness(5, 1, 1, 1);
            card.SetResourceReference(Border.BorderBrushProperty, "FaultLine");
        }
        else if (item.Tone == CheckUpTone.NotChecked)
        {
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceRecessed");
        }

        return card;
    }

    private static Grid Rows(CheckUpSection section, ImmutableArray<CheckUpRow> rows)
    {
        bool compares = section.ComparedHeading is not null;
        var table = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compares ? 1.5 : 3, GridUnitType.Star) });
        if (compares)
        {
            table.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        }

        void Add(string? text, int column, string? color)
        {
            TextBlock cell = Words(text ?? string.Empty, color, new Thickness(0, 2, 12, 2));
            Grid.SetRow(cell, table.RowDefinitions.Count - 1);
            Grid.SetColumn(cell, column);
            table.Children.Add(cell);
        }

        void AddRow(string? name, string? value, string? compared, string? color)
        {
            table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Add(name, 0, "Muted");
            Add(value, 1, color);
            if (compares)
            {
                Add(compared, 2, color);
            }
        }

        if (section.ValueHeading is not null)
        {
            AddRow(null, section.ValueHeading, section.ComparedHeading, "Muted");
        }

        foreach (CheckUpRow row in rows)
        {
            AddRow(row.Name, row.Value, row.Compared, null);
        }

        return table;
    }

    private static void AddList(StackPanel panel, string? title, ImmutableArray<string> lines)
    {
        if (lines.Length == 0)
        {
            return;
        }

        if (title is not null)
        {
            panel.Children.Add(Words(title, "Muted", new Thickness(0, 6, 0, 2)));
        }

        foreach (string line in lines)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            TextBlock text = Words(line);
            Grid.SetColumn(text, 1);
            row.Children.Add(Words("•", "Muted", new Thickness(0, 0, 8, 0)));
            row.Children.Add(text);
            panel.Children.Add(row);
        }
    }

    private static Border Caution(string text)
    {
        var card = new Border { Child = Words(text), Margin = new Thickness(0, 8, 0, 2) };
        card.SetResourceReference(StyleProperty, "CautionCard");
        return card;
    }

    private static TextBlock Words(string text, string? color = null, Thickness margin = default)
    {
        var words = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
        if (color is not null)
        {
            words.SetResourceReference(TextBlock.ForegroundProperty, color);
        }

        return words;
    }
}
