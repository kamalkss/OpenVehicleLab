using System.Windows;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.SensorCards;
using OpenVehicleLab.Desktop.Sensors;

namespace OpenVehicleLab.Desktop;

/// <summary>The Sensors page: cards in the Simple view, the technical table in Expert.</summary>
public partial class MainWindow
{
    private DiagnosticReportOnCards? _onCards;

    /// <summary>The sensors a person marked. Only the app itself saves them.</summary>
    internal SensorFavourites Favourites { get; set; } = new(null);

    internal SensorCardsView SensorCardsPanel => SensorCardsArea;

    private void ShowSensors()
    {
        SensorTableArea.Visibility = ShownWhen(!IsSimple);
        SensorCardsArea.Visibility = ShownWhen(IsSimple);
        if (!IsSimple)
        {
            return;
        }

        if (_loadedSession is not { } open)
        {
            _onCards = null;
            SensorCardsArea.ShowNothing();
            return;
        }

        var now = new DiagnosticReportOnCards(_currentReport, _car.Car?.Id, _ownNotes?.Value);
        if (now == _onCards)
        {
            return;
        }

        _onCards = now;
        SensorCardsArea.Favourites = Favourites;
        SensorCardsArea.Meaning = signal => SensorMeaningWords(_car, signal, _ownNotes?.Value?.ForSensor(signal));
        SensorCardsArea.DetailsWanted = ShowSensorDetails;
        SensorCardsArea.Show(SensorCardBuilder.Build(_currentReport), (open.SessionId, _activeWorkspace), now.Car);
    }

    /// <summary>An empty page of cards for a car that is about to be read.</summary>
    private SensorCardsView NewLiveCards(string car)
    {
        CarKnowledge known = CarKnowledge.Cars.FirstOrDefault(c => c.Car!.Id == car) ?? CarKnowledge.General;
        MyCarNotes? notes = MyCars.LoadNotes(car)?.Value;
        return new SensorCardsView { Favourites = Favourites, Meaning = signal => SensorMeaningWords(known, signal, notes?.ForSensor(signal)) };
    }

    private void ShowSensorDetails(SensorCard card)
    {
        LookInExpert(SensorTab);
        SelectSensor(row => SensorCardBuilder.KeyOf(row) == card.Key);
    }

    /// <summary>What the cards were made from, so that the same thing is not made twice.</summary>
    private sealed record DiagnosticReportOnCards(Core.Diagnostics.DiagnosticInvestigationReport Report, string? Car, MyCarNotes? Notes)
    {
        public bool Equals(DiagnosticReportOnCards? other) =>
            other is not null && ReferenceEquals(Report, other.Report) && Car == other.Car && ReferenceEquals(Notes, other.Notes);

        public override int GetHashCode() => HashCode.Combine(Report.SessionId, Car);
    }
}
