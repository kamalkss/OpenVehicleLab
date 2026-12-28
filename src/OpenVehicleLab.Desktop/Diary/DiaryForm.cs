using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Diary;
using OpenVehicleLab.Desktop.Baselines;

namespace OpenVehicleLab.Desktop.Diary;

/// <summary>The fields for one diary entry. It checks what was typed and says what to correct, and never changes a number by itself.</summary>
internal sealed class DiaryForm : Border
{
    private readonly TextBlock _heading = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _problem = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) };
    private readonly UIElement _title;
    private readonly UIElement _mileage;
    private readonly UIElement _litres;
    private readonly UIElement _codes;
    private readonly TextBlock _titleLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _tank = new();
    private DiaryKind _kind;
    private VehicleHistoryEntry? _changed;

    public DiaryForm()
    {
        SetResourceReference(StyleProperty, "Card");
        Margin = new Thickness(0, 4, 0, 10);
        Visibility = Visibility.Collapsed;
        _heading.SetResourceReference(StyleProperty, "SectionTitle");
        AutomationProperties.SetHeadingLevel(_heading, AutomationHeadingLevel.Level2);
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Assertive);
        _problem.SetResourceReference(TextBlock.ForegroundProperty, "Fault");

        var mileage = new StackPanel { Orientation = Orientation.Horizontal };
        mileage.Children.Add(MileageBox);
        mileage.Children.Add(UnitBox);
        var fields = new WrapPanel();
        fields.Children.Add(Field(Label("Date, such as 24/12/2026"), DateBox));
        fields.Children.Add(_title = Field(_titleLabel, TitleBox));
        fields.Children.Add(_mileage = Field(Label("Mileage on the counter"), mileage));
        fields.Children.Add(_litres = Field(Label("Litres"), LitresBox));
        fields.Children.Add(_codes = Field(Label("Fault codes, if any"), CodesBox));
        fields.Children.Add(Field(Label("More words, if you like"), NotesBox));
        fields.Children.Add(Field(Label(GarageSlotSelectionModel.Caption), SlotBox));
        _tank.Children.Add(FullBox);
        _tank.Children.Add(MissedBox);

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        SaveButton.SetResourceReference(StyleProperty, "Primary");
        buttons.Children.Add(SaveButton);
        buttons.Children.Add(CancelButton);
        var body = new StackPanel();
        foreach (UIElement part in new UIElement[] { _heading, fields, _tank, _problem, buttons })
        {
            body.Children.Add(part);
        }

        Child = body;
        Call(DateBox, "Date");
        Call(TitleBox, "Title");
        Call(MileageBox, "Mileage");
        Call(UnitBox, "Mileage unit");
        Call(LitresBox, "Litres");
        Call(CodesBox, "Fault codes");
        Call(NotesBox, "More words");
        Call(SlotBox, "Car label, local and never a vehicle number");
        SaveButton.Click += (_, _) => Save();
        CancelButton.Click += (_, _) => Close();
    }

    /// <summary>Stores an entry. Returns why it could not be stored, or null.</summary>
    internal Func<DiaryDraft, string?> SaveWanted { get; set; } = static _ => null;

    /// <summary>The form was closed, with or without saving.</summary>
    internal Action Closed { get; set; } = static () => { };

    internal TextBox DateBox { get; } = Box(150);

    internal TextBox TitleBox { get; } = Box(320, DiaryInput.MaxTitle);

    internal TextBox MileageBox { get; } = Box(120);

    internal ComboBox UnitBox { get; } = new() { ItemsSource = new[] { "miles", "km" }, SelectedIndex = 0, MinWidth = 80, Margin = new Thickness(6, 0, 0, 0) };

    internal TextBox LitresBox { get; } = Box(120);

    internal TextBox CodesBox { get; } = Box(200);

    internal TextBox NotesBox { get; } = Box(420, DiaryInput.MaxNotes);

    internal TextBox SlotBox { get; } = Box(150);

    /// <summary>The label a new entry starts with: the one the diary is filtered by.</summary>
    internal string? CurrentSlot { get; set; }

    internal CheckBox FullBox { get; } = new() { Content = "The tank is full now", Margin = new Thickness(0, 4, 0, 4) };

    internal CheckBox MissedBox { get; } = new() { Content = "I did not write down a fill-up before this one", Margin = new Thickness(0, 4, 0, 4) };

    internal Button SaveButton { get; } = new() { Content = "Save entry" };

    internal Button CancelButton { get; } = new() { Content = "Cancel" };

    internal string ProblemText => _problem.Text;

    internal void OpenNew(DiaryKind kind, bool inMiles)
    {
        Show(kind, null, inMiles);
        DateBox.Text = CarDiary.InWords(DateOnly.FromDateTime(DateTime.Now));
        SlotBox.Text = CurrentSlot ?? string.Empty;
        FullBox.IsChecked = true;
        (kind == DiaryKind.Fuel ? MileageBox : TitleBox).Focus();
    }

    internal void OpenFor(DiaryItem item, bool inMiles)
    {
        VehicleHistoryEntry entry = item.Entry!;
        Show(item.Kind, entry, entry.Odometer?.InMiles ?? inMiles);
        DateBox.Text = item.Day is { } day ? CarDiary.InWords(day) : entry.UserEventDate ?? string.Empty;
        TitleBox.Text = entry.Title;
        NotesBox.Text = entry.Notes;
        SlotBox.Text = entry.GarageSlotId ?? string.Empty;
        CodesBox.Text = string.Join(", ", item.Codes);
        MileageBox.Text = entry.Odometer?.Value.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty;
        LitresBox.Text = entry.Fuel?.Litres.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
        FullBox.IsChecked = entry.Fuel?.IsFull;
        MissedBox.IsChecked = entry.Fuel?.MissedBefore;
        DateBox.Focus();
    }

    internal void Close()
    {
        if (Visibility == Visibility.Visible)
        {
            Visibility = Visibility.Collapsed;
            Closed();
        }
    }

    private void Show(DiaryKind kind, VehicleHistoryEntry? changed, bool inMiles)
    {
        (_kind, _changed) = (kind, changed);
        foreach (TextBox box in new[] { DateBox, TitleBox, MileageBox, LitresBox, CodesBox, NotesBox, SlotBox })
        {
            box.Clear();
        }

        MissedBox.IsChecked = false;
        UnitBox.SelectedIndex = inMiles ? 0 : 1;
        _heading.Text = changed is not null ? "Change this entry" : kind switch
        {
            DiaryKind.Fuel => "New fuel fill-up",
            DiaryKind.Repair => "New repair or service",
            DiaryKind.Symptom => "New symptom",
            _ => "New note",
        };
        _titleLabel.Text = kind switch
        {
            DiaryKind.Repair => "What was done",
            DiaryKind.Symptom => "What you noticed",
            _ => "Your note",
        };
        bool fuel = kind == DiaryKind.Fuel;
        _title.Visibility = Shown(!fuel);
        _litres.Visibility = _tank.Visibility = Shown(fuel);
        _codes.Visibility = Shown(kind is DiaryKind.Repair or DiaryKind.Symptom);
        _mileage.Visibility = Shown(kind != DiaryKind.Note);
        Say(null);
        Visibility = Visibility.Visible;
        BringIntoView();
    }

    private void Save()
    {
        (DiaryDraft? draft, string? problem) = Read();
        problem ??= SaveWanted(draft!);
        Say(problem);
        if (problem is null)
        {
            Close();
        }
    }

    private (DiaryDraft? Draft, string? Problem) Read()
    {
        bool fuel = _kind == DiaryKind.Fuel;
        string date = DateBox.Text.Trim();
        DateOnly? day = DiaryInput.Date(date);
        if (date.Length == 0 && fuel)
        {
            return (null, "The date is missing.");
        }

        if (date.Length > 0 && day is null)
        {
            return (null, "The date was not understood. Write it as day/month/year, such as 24/12/2026.");
        }

        if (day > DateOnly.FromDateTime(DateTime.Now))
        {
            return (null, "The date is in the future.");
        }

        string title = fuel ? "Fuel" : TitleBox.Text.Trim();
        if (title.Length == 0)
        {
            return (null, $"'{_titleLabel.Text}' is empty.");
        }

        string typed = MileageBox.Text.Trim();
        decimal? mileage = DiaryInput.Mileage(typed);
        if (typed.Length > 0 && mileage is null)
        {
            return (null, "The mileage was not understood. Write it as a number, such as 82350.");
        }

        if (fuel && mileage is null && FullBox.IsChecked == true)
        {
            return (null, "The mileage is missing. Without it, there is no fuel use for a full tank.");
        }

        decimal? litres = fuel ? DiaryInput.Litres(LitresBox.Text) : null;
        if (fuel && litres is null)
        {
            return (null, LitresBox.Text.Trim().Length == 0 ? "The litres are missing." : "The litres were not understood. Write them as on the receipt, such as 45.32.");
        }

        string[] codes = [.. CodesBox.Text.ToUpperInvariant().Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Distinct()];
        if (Array.Find(codes, static c => !IsCode(c)) is { } wrong)
        {
            return (null, $"'{wrong}' is not a fault code. A code looks like P0301.");
        }

        var slot = new GarageSlotSelectionModel();
        if (!slot.Edit(SlotBox.Text))
        {
            return (null, slot.Problem);
        }

        return (new DiaryDraft(
            _kind, _changed, day, title, NotesBox.Text.Trim(), [.. codes],
            mileage is { } value ? new Odometer(value, UnitBox.SelectedIndex == 0) : null,
            litres is { } amount ? new FuelFillUp(amount, FullBox.IsChecked == true, MissedBox.IsChecked == true) : null,
            slot.SlotId), null);
    }

    /// <summary>P0301, or with the failure type of some makers P0301-11.</summary>
    private static bool IsCode(string text) =>
        text.Length is 5 or 8 && text[0] is 'P' or 'C' or 'B' or 'U' && text[1..5].All(char.IsAsciiHexDigit)
        && (text.Length == 5 || (text[5] == '-' && text[6..].All(char.IsAsciiHexDigit)));

    private void Say(string? problem)
    {
        _problem.Text = problem ?? string.Empty;
        _problem.Visibility = Shown(problem is not null);
    }

    private static StackPanel Field(TextBlock label, UIElement box)
    {
        var field = new StackPanel { Margin = new Thickness(0, 6, 14, 2) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        field.Children.Add(label);
        field.Children.Add(box);
        return field;
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBox Box(double width, int most = 40) => new()
    {
        MinWidth = width, MaxWidth = 560, MaxLength = most, Padding = new Thickness(6, 4, 6, 4), HorizontalAlignment = HorizontalAlignment.Left,
    };

    private static void Call(DependencyObject control, string name) => AutomationProperties.SetName(control, name);

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
}
