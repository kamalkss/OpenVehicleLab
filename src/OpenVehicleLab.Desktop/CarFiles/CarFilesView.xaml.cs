using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Desktop.Findings;

namespace OpenVehicleLab.Desktop.CarFiles;

/// <summary>What is known about the chosen car: the built-in facts, and the person's own notes under their own heading.</summary>
public partial class CarFilesView : UserControl
{
    private bool _showing;

    public CarFilesView()
    {
        InitializeComponent();
        CarChoice.DisplayMemberPath = nameof(CarDescription.Name);
        CarChoice.ItemsSource = CarKnowledge.Cars.Select(static c => c.Car).ToArray();
    }

    /// <summary>The person chose another car.</summary>
    internal Action<CarDescription>? CarChosen { get; set; }

    internal Action? FolderWanted { get; set; }

    internal Action? ReadAgainWanted { get; set; }

    internal void Show(CarKnowledge knowledge, CarFileResult<MyCarNotes>? own, bool fromRecording, ProductionRulesModel limits)
    {
        _showing = true;
        CarChoice.SelectedItem = knowledge.Car;
        _showing = false;

        Card.Visibility = knowledge.Car is null ? Visibility.Collapsed : Visibility.Visible;
        ChoiceText.Text = knowledge.Car is null
            ? "Choose your car. A recording read from one of these cars chooses it for you."
            : fromRecording ? "Chosen by the open recording." : "Chosen by you.";
        if (knowledge.Car is not { } car)
        {
            return;
        }

        FactsText.Text = Facts(car);
        NotesText.Text = own switch
        {
            null => "None yet.",
            { Value: { } notes } => Notes(notes),
            _ => $"{MyCarFolder.NotesFile} was not used:{Environment.NewLine}{string.Join(Environment.NewLine, own.Errors)}",
        };
        ShowLimits(limits);
    }

    internal void ShowLimits(ProductionRulesModel limits) =>
        LimitsText.Text = string.Join(Environment.NewLine, limits.LimitErrors.Prepend($"Limits for the checks: {limits.LimitStatus}"));

    private static string Facts(CarDescription car)
    {
        var text = new StringBuilder();
        foreach (CarFact fact in car.Facts)
        {
            string name = char.ToUpperInvariant(fact.Name[0]) + fact.Name[1..];
            string state = fact.Status == CarFactStatus.Confirmed ? "confirmed" : "expected, not confirmed on the car";
            text.AppendLine(CultureInfo.InvariantCulture, $"{name}: {fact.Value} ({state}). Source: {string.Join("; ", fact.Sources.Select(static s => s.Publisher).Distinct())}.");
        }

        text.Append(CarProfile.All.Any(c => c.Id == car.Id && c.IsBlocked)
            ? "The connection type of this car is not known. The car version of the app can read it only over Bluetooth LE, which looks for it first. Its explanations can be used."
            : "The app can read this car.");
        return text.ToString();
    }

    private static string Notes(MyCarNotes notes)
    {
        string[] lines =
        [
            .. notes.Notes is { } general ? [general] : Array.Empty<string>(),
            .. notes.Faults.Select(static n => $"{n.Subject}: {n.Text}"),
            .. notes.Sensors.Select(static n => $"{DiagnosticSensorCatalogBuilder.FormatSignalName(n.Subject)}: {n.Text}"),
        ];
        return lines.Length == 0 ? "None yet." : string.Join(Environment.NewLine, lines);
    }

    private void CarChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_showing && CarChoice.SelectedItem is CarDescription car)
        {
            CarChosen?.Invoke(car);
        }
    }

    private void FolderButton_Click(object sender, RoutedEventArgs e) => FolderWanted?.Invoke();

    private void ReadAgainButton_Click(object sender, RoutedEventArgs e) => ReadAgainWanted?.Invoke();
}
