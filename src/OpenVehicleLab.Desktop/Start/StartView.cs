using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace OpenVehicleLab.Desktop.Start;

/// <summary>What the Start page shows. Every text is ready to read.</summary>
/// <param name="Car">Null when no car is known.</param>
/// <param name="Reading">The name of the last reading of a car, or null.</param>
/// <param name="ReadingText">What that reading said about fault codes, or why there is nothing to say.</param>
/// <param name="Cautions">Reasons not to rely on what is shown.</param>
/// <param name="CannotRead">Why a car cannot be read here, or null when it can.</param>
/// <param name="ExportName">What Export report would save, or null.</param>
internal sealed record StartState(
    string? Car, string? Reading, string ReadingText, IReadOnlyList<string> Cautions, string? CannotRead, string? ExportName);

/// <summary>The first page: the car, its last reading, and the few things a person does most. It never connects by itself.</summary>
public sealed class StartView : UserControl
{
    private readonly StackPanel _page = new() { MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 12, 14, 14) };
    private readonly TextBlock _title = Words("Start");
    private readonly TextBlock _car = Words();
    private readonly TextBlock _reading = Words();
    private readonly TextBlock _readingText = Words();
    private readonly StackPanel _cautions = new();
    private readonly WrapPanel _actions = new() { Margin = new Thickness(0, 14, 0, 0) };
    private readonly Dictionary<Button, TextBlock> _explanations = [];

    public StartView()
    {
        SetResourceReference(ForegroundProperty, "Ink");
        FontWeight = FontWeights.Normal; // The tab around it is semi-bold.
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _page,
        };

        _title.SetResourceReference(StyleProperty, "ScreenTitle");
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level1);
        _page.Children.Add(_title);
        _page.Children.Add(_cautions);
        _page.Children.Add(Card("Your car", _car, null, ChangeCarButton));
        _page.Children.Add(Card("Last reading of a car", _reading, _readingText, null));
        _page.Children.Add(_actions);

        ReadCarButton = Action("Read my car", "Step by step. Nothing connects until you say so.", "Primary");
        OpenLastButton = Action("Open last check-up", "What the car answered, in plain words.");
        DiaryButton = Action("Car diary", "Your fuel, repairs and notes, beside your readings.");
        ExportButton = Action("Export report", string.Empty);
        AskAiButton = Action("Ask AI", "Let Claude or Codex look at your saved readings.");
        DemoButton = Action("Try the demo", "Invented values. No car is needed.");
        ChangeCarButton.Content = "Choose or correct the car";
        ChangeCarButton.HorizontalAlignment = HorizontalAlignment.Left;
        ChangeCarButton.Margin = new Thickness(0, 8, 0, 0);
        Show(new StartState(null, null, "No reading of a car is saved yet.", [], null, null));
    }

    internal Button ChangeCarButton { get; } = new();

    internal Button ReadCarButton { get; }

    internal Button OpenLastButton { get; }

    internal Button DiaryButton { get; }

    internal Button ExportButton { get; }

    internal Button AskAiButton { get; }

    internal Button DemoButton { get; }

    internal void Show(StartState state)
    {
        _title.FontSize = Math.Max(22, FontSize * 1.5);
        _car.Text = state.Car ?? "Not chosen yet. The first reading chooses it, or you can.";
        _reading.Text = state.Reading ?? "None yet";
        _readingText.Text = state.ReadingText;
        _cautions.Children.Clear();
        foreach (string caution in state.Cautions)
        {
            var card = new Border { Child = Words(caution), Margin = new Thickness(0, 8, 0, 2) };
            card.SetResourceReference(StyleProperty, "CautionCard");
            _cautions.Children.Add(card);
        }

        Offer(ReadCarButton, state.CannotRead is null, state.CannotRead ?? "Step by step. Nothing connects until you say so.");
        Offer(OpenLastButton, state.Reading is not null, state.Reading is null ? "There is no reading of a car yet." : "What the car answered, in plain words.");
        Offer(ExportButton, state.ExportName is not null, state.ExportName is { } name ? $"Saves '{name}' as files to read or send." : "Open a recording first.");
    }

    private void Offer(Button button, bool possible, string explanation)
    {
        button.IsEnabled = possible;
        _explanations[button].Text = explanation;
        AutomationProperties.SetHelpText(button, explanation);
    }

    private static Border Card(string heading, TextBlock main, TextBlock? more, Button? button)
    {
        var body = new StackPanel();
        TextBlock title = Words(heading);
        title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        body.Children.Add(title);
        main.FontWeight = FontWeights.SemiBold;
        main.Margin = new Thickness(0, 2, 0, 0);
        body.Children.Add(main);
        if (more is not null)
        {
            more.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(more);
        }

        if (button is not null)
        {
            body.Children.Add(button);
        }

        var card = new Border { Child = body, Margin = new Thickness(0, 10, 0, 0) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    /// <summary>A large button with its explanation under it. The explanation is outside the button, so it stays readable while the button is off.</summary>
    private Button Action(string name, string explanation, string? style = null)
    {
        var button = new Button { Content = name, MinHeight = 48, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0) };
        if (style is not null)
        {
            button.SetResourceReference(StyleProperty, style);
        }

        AutomationProperties.SetName(button, name);
        TextBlock text = Words(explanation);
        text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        text.Margin = new Thickness(2, 4, 2, 0);
        _explanations[button] = text;
        AutomationProperties.SetHelpText(button, explanation);
        var tile = new StackPanel { Width = 270, Margin = new Thickness(0, 0, 14, 16) };
        tile.Children.Add(button);
        tile.Children.Add(text);
        _actions.Children.Add(tile);
        return button;
    }

    private static TextBlock Words(string text = "") => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
