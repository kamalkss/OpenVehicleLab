using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Desktop.Sensors;

namespace OpenVehicleLab.Desktop.Car.Wizard;

/// <summary>What the wizard needs from the window around it. Tests give their own.</summary>
internal sealed record WizardHost
{
    /// <summary>The window closes this monitor when it closes, and tells it where to record.</summary>
    public required Action<AcquisitionMonitor> MonitorCreated { get; init; }

    public required Action<CarLinkState> LinkChanged { get; init; }

    /// <summary>Opens a saved recording in the app. Null when it could not be opened.</summary>
    public required Func<string, string, Task<SessionOverview?>> OpenRecording { get; init; }

    public required Action ShowSensors { get; init; }

    /// <summary>Opens the check-up of the recording that was just opened.</summary>
    public required Action ShowCheckUp { get; init; }

    public required Func<Task> ExportReport { get; init; }

    /// <summary>Puts text on the clipboard.</summary>
    public required Action<string> CopyText { get; init; }

    /// <summary>Gives the window the adapter report of a recording, so that Export report can add it.</summary>
    public required Action<string, string> KeepAdapterReport { get; init; }

    /// <summary>Gives the window the guided test of a recording, so that Export report can add it.</summary>
    public Action<string, GuidedTestResult>? KeepGuidedResult { get; init; }

    public required Func<Task<PcState>> ReadPc { get; init; }

    public required LastCar LastCar { get; init; }

    /// <summary>Keeps the results of guided tests. Null when they are not kept.</summary>
    public LocalGuidedTestStore? TestResults { get; init; }

    /// <summary>Makes a page of sensor cards for the car with this ID. Null when there are only the technical live values.</summary>
    public Func<string, SensorCardsView>? NewCards { get; init; }
}
