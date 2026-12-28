using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Diary;

namespace OpenVehicleLab.Desktop.Diary;

/// <summary>The diary of one car: fuel, repairs, symptoms and notes, between the readings of the car.</summary>
public sealed class DiaryView : UserControl
{
    private const int FirstItems = 100;
    private const string Everything = "Everything";
    private const string EveryLabel = "All car labels";
    private static readonly (string Name, DiaryKind? Kind)[] Filters =
        [(Everything, null), ("Readings", DiaryKind.Reading), ("Fuel", DiaryKind.Fuel), ("Repairs", DiaryKind.Repair), ("Symptoms", DiaryKind.Symptom), ("Notes", DiaryKind.Note)];

    private readonly StackPanel _page = new() { Margin = new Thickness(14, 12, 14, 14) };
    private readonly TextBlock _title = Words("Car diary");
    private readonly TextBlock _car = Words();
    private readonly StackPanel _cautions = new();
    private readonly TextBlock _fuel = Words();
    private readonly TextBlock _status = Words();
    private readonly StackPanel _list = new();
    private DiaryPage _shown = new(null, [], CarDiary.Build([], []), [], false);
    private bool _all;
    private bool _showing;

    public DiaryView()
    {
        SetResourceReference(ForegroundProperty, "Ink");
        FontWeight = FontWeights.Normal; // The tab around it is semi-bold.
        var body = new Grid(); // Always as wide as there is room for, so nothing jumps when a form opens.
        body.ColumnDefinitions.Add(new ColumnDefinition { MaxWidth = 900 });
        body.Children.Add(_page);
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = body,
        };
        _title.SetResourceReference(StyleProperty, "ScreenTitle");
        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level1);
        AutomationProperties.SetName(CarBox, "Car");
        CarBox.SelectionChanged += (_, _) =>
        {
            if (!_showing && CarBox.SelectedItem is DiaryCar car)
            {
                CarWanted(car);
            }
        };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        var add = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
        foreach ((Button button, DiaryKind kind) in new[]
        {
            (AddFuelButton, DiaryKind.Fuel), (AddRepairButton, DiaryKind.Repair), (AddSymptomButton, DiaryKind.Symptom), (AddNoteButton, DiaryKind.Note),
        })
        {
            button.Click += (_, _) => Form.OpenNew(kind, InMiles);
            add.Children.Add(button);
        }

        var fuel = new StackPanel();
        TextBlock heading = Words("Fuel use");
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        fuel.Children.Add(heading);
        _fuel.FontWeight = FontWeights.SemiBold;
        fuel.Children.Add(_fuel);

        AutomationProperties.SetName(FilterBox, "Show");
        FilterBox.ItemsSource = Filters.Select(static f => f.Name).ToArray();
        FilterBox.SelectedIndex = 0;
        FilterBox.SelectionChanged += (_, _) => ShowItems();
        AutomationProperties.SetName(SlotBox, "Car label filter");
        SlotBox.SelectionChanged += (_, _) =>
        {
            if (!_showing && SlotBox.SelectedItem is string chosen)
            {
                SlotWanted(chosen == EveryLabel ? null : chosen);
            }
        };
        var tools = new WrapPanel { Margin = new Thickness(0, 10, 0, 4) };
        TextBlock show = Words("Show");
        show.VerticalAlignment = VerticalAlignment.Center;
        show.Margin = new Thickness(0, 0, 6, 0);
        InReportsBox.VerticalAlignment = VerticalAlignment.Center;
        foreach (UIElement tool in new UIElement[] { show, FilterBox, SlotBox, SaveTableButton, InReportsBox })
        {
            tools.Children.Add(tool);
        }

        ShowMoreButton.Click += (_, _) =>
        {
            _all = true;
            ShowItems();
        };
        SaveTableButton.Click += (_, _) => SaveTableWanted();
        Form.SaveWanted = draft => EntryWanted(draft);
        Form.Closed = () => FilterBox.Focus();
        foreach (UIElement part in new UIElement[] { _title, CarBox, _car, _cautions, Card(fuel), add, Form, tools, _status, _list, ShowMoreButton })
        {
            _page.Children.Add(part);
        }

        Show(_shown);
    }

    /// <summary>Stores an entry. Returns why not, or null.</summary>
    internal Func<DiaryDraft, string?> EntryWanted { get; set; } = static _ => null;

    /// <summary>The person wants the diary of another car. It changes nothing else in the window.</summary>
    internal Action<DiaryCar> CarWanted { get; set; } = static _ => { };

    /// <summary>The person wants the entries of one car label, or of all with null.</summary>
    internal Action<string?> SlotWanted { get; set; } = static _ => { };

    internal Action<VehicleHistoryEntry> DeleteWanted { get; set; } = static _ => { };

    internal Action<DiaryReading> OpenWanted { get; set; } = static _ => { };

    internal Action<RepairReadings> CompareWanted { get; set; } = static _ => { };

    internal Action SaveTableWanted { get; set; } = static () => { };

    internal Button AddFuelButton { get; } = new() { Content = "Add fuel" };

    internal Button AddRepairButton { get; } = new() { Content = "Add repair or service" };

    internal Button AddSymptomButton { get; } = new() { Content = "Add symptom" };

    internal Button AddNoteButton { get; } = new() { Content = "Add note" };

    internal ComboBox CarBox { get; } = new() { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 4) };

    internal ComboBox FilterBox { get; } = new() { MinWidth = 130, Margin = new Thickness(0, 0, 10, 0) };

    /// <summary>Hidden until an entry carries a car label.</summary>
    internal ComboBox SlotBox { get; } = new() { MinWidth = 130, Margin = new Thickness(0, 0, 10, 0) };

    internal Button SaveTableButton { get; } = new() { Content = "Save as table (CSV)" };

    /// <summary>Off at every start, because the diary can hold private words.</summary>
    internal CheckBox InReportsBox { get; } = new() { Content = "Put the diary of the car in reports that I export", Margin = new Thickness(10, 0, 0, 0) };

    internal Button ShowMoreButton { get; } = new() { HorizontalAlignment = HorizontalAlignment.Left };

    internal DiaryForm Form { get; } = new();

    internal IReadOnlyList<DiaryItem> Items => _shown.Diary.Items;

    internal DiaryPage Page => _shown;

    internal string FuelText => _fuel.Text;

    /// <summary>The unit that was used last. In a new diary miles, as on a car from the UK.</summary>
    private bool InMiles => Items.Select(static i => i.Entry?.Odometer).FirstOrDefault(static o => o is not null)?.InMiles ?? true;

    internal void Show(DiaryPage page)
    {
        if (page.Car?.Id != _shown.Car?.Id)
        {
            Form.Close(); // What was typed belongs to the other car.
            _all = false;
        }

        _shown = page;
        _title.FontSize = Math.Max(22, FontSize * 1.5);
        _showing = true;
        CarBox.ItemsSource = page.Cars;
        CarBox.SelectedItem = page.Car;
        IReadOnlyList<string> slots = page.Slots ?? [];
        SlotBox.ItemsSource = slots.Prepend(EveryLabel).ToArray();
        SlotBox.SelectedItem = page.Slot ?? EveryLabel;
        SlotBox.Visibility = Shown(slots.Count > 0);
        Form.CurrentSlot = page.Slot;
        _showing = false;
        _car.Text = page.Car is null ? "Choose the car first." : string.Empty;
        _car.Visibility = Shown(page.Car is null);
        _fuel.Text = page.Diary.Fuel.Summary;
        AddFuelButton.IsEnabled = AddRepairButton.IsEnabled = AddSymptomButton.IsEnabled = AddNoteButton.IsEnabled = page.Car is not null && page.CanWrite;
        SaveTableButton.IsEnabled = page.Diary.Items.Length > 0 && page.CanWrite;
        _cautions.Children.Clear();
        foreach (string caution in page.Cautions)
        {
            var card = new Border { Child = Words(caution), Margin = new Thickness(0, 8, 0, 2) };
            card.SetResourceReference(StyleProperty, "CautionCard");
            _cautions.Children.Add(card);
        }

        ShowItems();
    }

    private void ShowItems()
    {
        DiaryKind? kind = Filters[Math.Max(0, FilterBox.SelectedIndex)].Kind;
        DiaryItem[] items = [.. Items.Where(i => kind is null || i.Kind == kind)];
        DiaryItem[] drawn = _all ? items : [.. items.Take(FirstItems)];
        _list.Children.Clear();
        foreach (DiaryItem item in drawn)
        {
            _list.Children.Add(Card(Line(item)));
        }

        ShowMoreButton.Content = string.Create(CultureInfo.InvariantCulture, $"Show {items.Length - drawn.Length} older entries");
        ShowMoreButton.Visibility = Shown(items.Length > drawn.Length);
        _status.Text = items.Length > 0 || _shown.Car is null ? string.Empty
            : kind is null ? "Nothing is written down yet. Readings of this car appear here by themselves."
            : "There is nothing of this kind in the diary.";
        _status.Visibility = Shown(_status.Text.Length > 0);
    }

    private StackPanel Line(DiaryItem item)
    {
        var line = new StackPanel();
        TextBlock when = Words($"{item.When} · {item.Label}");
        when.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        line.Children.Add(when);
        TextBlock title = Words(item.Entry?.Fuel is { } fuel ? FuelWords(fuel, item.Entry.Odometer) : item.Title);
        title.FontWeight = FontWeights.SemiBold;
        line.Children.Add(title);
        foreach (string? more in new[]
        {
            item.FuelUse?.Text,
            item.Entry is { Fuel: null, Odometer: { } odometer } ? $"At {Distance(odometer)}" : null,
            item.Codes.Length > 0 ? $"Fault codes: {string.Join(", ", item.Codes)}" : null,
            item.Notes,
            item.Entry?.GarageSlotId is { } slot ? $"Car label: {slot}" : null,
        })
        {
            if (!string.IsNullOrWhiteSpace(more))
            {
                line.Children.Add(Words(more));
            }
        }

        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (item.Reading is { } reading)
        {
            Add(actions, item, "Open check-up", () => OpenWanted(reading));
        }

        if (item.Kind == DiaryKind.Repair)
        {
            RepairReadings around = _shown.Diary.Around(item);
            Button compare = Add(actions, item, "Compare before and after", () => CompareWanted(around));
            compare.IsEnabled = around.WhyNot is null;
            TextBlock with = Words(around.WhyNot ?? $"Compares {around.Before!.Name} with {around.After!.Name}.");
            with.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            line.Children.Add(with);
        }

        if (item is { IsYours: true, Entry: { } entry })
        {
            Add(actions, item, "Change", () => Form.OpenFor(item, InMiles)).IsEnabled = _shown.CanWrite;
            var ask = new WrapPanel { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            TextBlock question = Words("Delete this entry? It cannot be brought back.");
            question.VerticalAlignment = VerticalAlignment.Center;
            question.Margin = new Thickness(0, 0, 8, 0);
            ask.Children.Add(question);
            Button delete = Add(actions, item, "Delete", () => { });
            Add(ask, item, "Yes, delete it", () =>
            {
                DeleteWanted(entry);
                FilterBox.Focus();
            });
            Button keep = Add(ask, item, "Keep it", () =>
            {
                (ask.Visibility, actions.Visibility) = (Visibility.Collapsed, Visibility.Visible);
                delete.Focus();
            });
            delete.Click += (_, _) =>
            {
                (ask.Visibility, actions.Visibility) = (Visibility.Visible, Visibility.Collapsed);
                keep.Focus();
            };
            line.Children.Add(actions);
            line.Children.Add(ask);
        }
        else
        {
            line.Children.Add(actions);
        }

        return line;
    }

    private static Button Add(WrapPanel panel, DiaryItem item, string text, Action work)
    {
        var button = new Button { Content = text, Tag = item };
        AutomationProperties.SetName(button, $"{text}: {item.Label}, {item.When}, {(item.Kind == DiaryKind.Fuel ? item.FuelUse?.Text : item.Title)}");
        button.Click += (_, _) => work();
        panel.Children.Add(button);
        return button;
    }

    private static string FuelWords(FuelFillUp fuel, Odometer? odometer) => string.Create(
        CultureInfo.InvariantCulture, $"{fuel.Litres:0.###} litres, {(fuel.IsFull ? "full tank" : "not a full tank")}{(odometer is null ? string.Empty : ", at " + Distance(odometer))}");

    private static string Distance(Odometer odometer) =>
        string.Create(CultureInfo.InvariantCulture, $"{odometer.Value:#,0.##} {(odometer.InMiles ? "miles" : "km")}");

    private static Border Card(UIElement body)
    {
        var card = new Border { Child = body, Margin = new Thickness(0, 8, 0, 0) };
        card.SetResourceReference(StyleProperty, "Card");
        return card;
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private static TextBlock Words(string text = "") => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
