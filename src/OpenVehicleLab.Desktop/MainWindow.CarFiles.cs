using System.IO;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Desktop.CarFiles;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop;

/// <summary>Which car the window shows, and the files about it. A recording that knows its car chooses it.</summary>
public partial class MainWindow
{
    private string? _carFromRecording;
    private CarKnowledge _car = CarKnowledge.General;
    private CarFileResult<MyCarNotes>? _ownNotes;

    /// <summary>Where the person's own car files are.</summary>
    internal MyCarFolder MyCars { get; set; } = MyCarFolder.ForThisUser();

    internal CarFilesView CarFilesPanel => CarFilesArea;

    private void InitializeCarFiles()
    {
        CarFilesArea.CarChosen = async car =>
        {
            LoadVehicleProfileIntoForm(CarKnowledge.Cars.First(c => c.Car == car).ToProfile());
            _carFromRecording = null;
            await ReinvestigateCurrentAsync().ConfigureAwait(true);
        };
        CarFilesArea.FolderWanted = OpenMyCarFolder;
        CarFilesArea.ReadAgainWanted = () =>
        {
            ReadOwnFiles(alsoLimits: true);
            FooterStatusText.Text = "Read your own car files again.";
        };
        SensorsGrid.SelectionChanged += (_, _) => ShowSensorMeaning();
        ProductionRules.Model.Changed += (_, _) => CarFilesArea.ShowLimits(ProductionRules.Model);
        ProductionRules.ActiveCarLimitsPath = () => _car.Car?.Id is { } id ? MyCars.LimitsPath(id) : null;
    }

    /// <summary>The car for a recording that does not say which car it is. A car that only came from the last recording is forgotten.</summary>
    private VehicleApplicabilityProfile ProfileFor(SessionReference target)
    {
        VehicleApplicabilityProfile form = BuildProfileFromForm();
        return !IsOpenNow(target) && form.ProfileId == _carFromRecording ? VehicleApplicabilityProfile.Unknown : form;
    }

    private bool IsOpenNow(SessionReference target) =>
        _loadedSession is not null && _activeSessionReference is { } open
        && open.SessionId == target.SessionId && open.WorkspaceRoot == target.WorkspaceRoot;

    /// <summary>Takes over the car of a newly opened recording, or the one that was used to open it.</summary>
    private void AdoptCar(LoadedDiagnosticSession session, VehicleApplicabilityProfile used, bool recognized)
    {
        if (recognized && CarKnowledge.FromScenario(session.Snapshot?.Provenance.ScenarioId)?.Car is { } car)
        {
            _carFromRecording = car.Id;
            LoadVehicleProfileIntoForm(session.Report.VehicleProfile);
            return;
        }

        if (used == VehicleApplicabilityProfile.Unknown)
        {
            _carFromRecording = null;
            LoadVehicleProfileIntoForm(used);
        }

        _currentProfile = used;
    }

    private void ShowCarFiles(DiagnosticInvestigationReport report)
    {
        CarKnowledge car = CarKnowledge.For(report.VehicleProfile);
        bool changed = !ReferenceEquals(car, _car);
        _car = car;
        ReadOwnFiles(alsoLimits: changed);
    }

    private void ReadOwnFiles(bool alsoLimits)
    {
        string? id = _car.Car?.Id;
        _ownNotes = id is null ? null : MyCars.LoadNotes(id);
        CarFilesArea.Show(_car, _ownNotes, id is not null && id == _carFromRecording, ProductionRules.Model);
        ShowCarName();
        ShowSelectedFault();
        ShowSensorMeaning();
        ShowSensors();
        ProductionRules.EditLimitsButton.IsEnabled = id is not null;
        if (!alsoLimits || id is null)
        {
            return;
        }

        string limits = MyCars.LimitsPath(id);
        if (File.Exists(limits))
        {
            _ = ProductionRules.Model.LoadLimitsAsync(limits);
        }
        else if (ProductionRules.Model.LimitsPath == limits)
        {
            _ = ProductionRules.Model.RemoveLimitsAsync();
        }
    }

    /// <summary>The person's own words about a fault, clearly marked, or nothing.</summary>
    private string OwnFaultNote(string code) => _ownNotes?.Value?.ForFault(code) is { } note
        ? $"{Environment.NewLine}{Environment.NewLine}Your own note (not checked by the app):{Environment.NewLine}  {note.ReplaceLineEndings(Environment.NewLine + "  ")}"
        : string.Empty;

    private void ShowSensorMeaning() => SensorMeaningText.Text = SensorsGrid.SelectedItem is DiagnosticSensorCatalogRow row
        ? SensorMeaning(_car, row.SignalId, _ownNotes?.Value?.ForSensor(row.SignalId))
        : "Select a sensor to see what it means.";

    /// <summary>What a sensor is, why it matters, who says so, and the person's own words below that.</summary>
    internal static string SensorMeaning(CarKnowledge car, string signalId, string? ownNote) =>
        string.Join(Environment.NewLine + Environment.NewLine, DiagnosticSensorCatalogBuilder.FormatSignalName(signalId), SensorMeaningWords(car, signalId, ownNote));

    /// <summary>The same without the name.</summary>
    internal static string SensorMeaningWords(CarKnowledge car, string signalId, string? ownNote)
    {
        List<string> parts = car.Sensor(signalId) is { Meaning: { } meaning } sensor
            ? [meaning, $"Why it matters: {sensor.WhyItMatters}", $"Sources: {string.Join("; ", sensor.Sources.Select(static s => $"{s.Publisher}: {s.Title}"))}"]
            : ["No explanation is stored for this value."];
        if (car.Sensor(signalId) is { } known)
        {
            parts.Insert(parts.Count > 1 ? parts.Count - 1 : parts.Count, $"How this value is made: {OriginWords(known.Origin)}");
        }

        if (ownNote is not null)
        {
            parts.Add($"Your own note (not checked by the app): {ownNote.ReplaceLineEndings(Environment.NewLine)}");
        }

        return string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    private static string OriginWords(DataOrigin origin) => origin switch
    {
        DataOrigin.DirectPhysical => "measured by a sensor.",
        DataOrigin.EcuFiltered => "measured, then smoothed by the car's computer.",
        DataOrigin.Calculated => "worked out by the car's computer from other values.",
        DataOrigin.EstimatedModelled => "usually estimated by the car's computer, not measured directly.",
        DataOrigin.Commanded => "what the car's computer asks for, which is not proof that it happened.",
        DataOrigin.LearnedAdaptation => "learned by the car's computer over time.",
        DataOrigin.StatusFlag => "a yes or no that the car's computer reports.",
        DataOrigin.DiagnosticResult => "the result of a test the car ran on itself.",
        DataOrigin.Counter => "counted up by the car's computer.",
        DataOrigin.Identification => "a fixed fact about the car.",
        _ => "not known.",
    };

    private void OpenMyCarFolder()
    {
        if (_car.Car is not { } car)
        {
            return;
        }

        try
        {
            OpenReportFolder(MyCars.Prepare(car));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            ShowError("Folder Not Opened", "The folder for your own car files could not be made or opened. Check that the disk is not full or read-only.");
        }
    }
}
