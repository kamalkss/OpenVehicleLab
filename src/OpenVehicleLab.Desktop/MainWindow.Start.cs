using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Desktop.Start;
using OpenVehicleLab.Desktop.Themes;

namespace OpenVehicleLab.Desktop;

/// <summary>The Start page, and where readings of a car and demos are kept.</summary>
public partial class MainWindow
{
    private string? _carFolder;
    private LastReading _lastReading = LastReading.None;
    private int _startGeneration;
    private bool _openingFromStart;

    /// <summary>True while a reading that just ended is opened. The person did not ask to see it now.</summary>
    private bool OpeningByItself { get; set; }

    /// <summary>Set only in the build that can read a car.</summary>
    internal Action? ReadCar { get; set; }

    internal StartView StartPanel => StartArea;

    /// <summary>Where demos go when no other folder is open. Windows may empty it at any time.</summary>
    internal static string DemoWorkspace { get; } = SessionReference.NormalizeWorkspaceRoot(Path.Combine(Path.GetTempPath(), "ovl-desktop-demo"));

    /// <summary>Where a new reading of a car goes, or null for the usual car folder. Never the demo folder.</summary>
    private string? CarWorkspace => IsSameFolder(_activeWorkspace, DemoWorkspace) ? null : _activeWorkspace;

    /// <summary>A demo is not put between the readings of a car.</summary>
    private string WorkspaceForDemo => string.IsNullOrWhiteSpace(_activeWorkspace) || IsSameFolder(_activeWorkspace, _carFolder)
        ? DemoWorkspace
        : SessionReference.NormalizeWorkspaceRoot(_activeWorkspace);

    /// <summary>For the start of the app: the view that was used last, and the folder with the readings of a car.</summary>
    internal void BeginAtStart(UiPreferences preferences, string carFolder)
    {
        _preferences = preferences;
        _carFolder = SessionReference.NormalizeWorkspaceRoot(carFolder);
        ShowView(preferences.View);
        RefreshStart();
    }

    private void InitializeStart()
    {
        StartArea.ReadCarButton.Click += (_, _) => ReadCar?.Invoke();
        StartArea.OpenLastButton.Click += async (_, _) => await FromStartAsync(OpenLastReadingAsync, CheckUpTab).ConfigureAwait(true);
        StartArea.DemoButton.Click += async (_, _) => await FromStartAsync(OpenDemoAsync, CheckUpTab).ConfigureAwait(true);
        StartArea.ExportButton.Click += async (_, _) => await FromStartAsync(ExportFromStartAsync, null).ConfigureAwait(true);
        StartArea.DiaryButton.Click += (_, _) => MainTabs.SelectedItem = DiaryTab;
        StartArea.AskAiButton.Click += (_, _) => ShowAskAi();
        StartArea.ChangeCarButton.Click += (_, _) => MainTabs.SelectedItem = VehicleTab;
        InitializeDiary();
        WireTrends();
        ShowStart();
    }

    /// <summary>One thing at a time, however often the button is pressed.</summary>
    private async Task FromStartAsync(Func<Task<bool>> work, TabItem? then)
    {
        if (_openingFromStart)
        {
            return;
        }

        _openingFromStart = true;
        try
        {
            if (await work().ConfigureAwait(true) && then is not null && !_isClosed)
            {
                MainTabs.SelectedItem = then;
            }
        }
        finally
        {
            _openingFromStart = false;
        }
    }

    private async Task<bool> OpenLastReadingAsync() =>
        _lastReading.Recording is { } last && GuardNoActiveAcquisition("open a saved recording") && await OpenSessionCoreAsync(last.Reference).ConfigureAwait(true);

    private async Task<bool> OpenDemoAsync()
    {
        string? before = _loadedSession?.SessionId;
        await LoadSyntheticDemoSessionAsync().ConfigureAwait(true);
        return _loadedSession is { } now && now.SessionId != before;
    }

    private async Task<bool> ExportFromStartAsync()
    {
        if (_loadedSession is null && !await OpenLastReadingAsync().ConfigureAwait(true))
        {
            return false;
        }

        await ExportReportAsync().ConfigureAwait(true);
        return true;
    }

    /// <summary>A recording that is opened from the Start page is shown at once. On every other page the person stays there.</summary>
    private void LeaveStart()
    {
        if (!ReferenceEquals(MainTabs.SelectedItem, StartTab))
        {
            return;
        }

        if (OpeningByItself)
        {
            RefreshStart();
        }
        else
        {
            // The Monitor page may be showing the simulator or the live car.
            MainTabs.SelectedItem = IsSimple || _activeMode != ReplayMode ? CheckUpTab : MonitorTab;
        }
    }

    /// <summary>Looks for the last reading again. It only reads saved files.</summary>
    internal async void RefreshStart()
    {
        ShowStart();
        if (_carFolder is not { } folder || _isClosed)
        {
            return;
        }

        int generation = ++_startGeneration;
        CancellationToken stop = _windowShutdownCts.Token;
        string? open = CarWorkspace;
        LastReading before = _lastReading;
        try
        {
            LastReading last = await Task.Run(
                async () =>
                {
                    IReadOnlyList<NamedRecording> found = _recordings.Read([folder, open], DateTimeOffset.UtcNow, stop);
                    return found.SequenceEqual(before.From) ? before : await LastReading.FindAsync(found, stop).ConfigureAwait(false);
                },
                stop).ConfigureAwait(true);
            if (generation != _startGeneration || _isClosed)
            {
                return;
            }

            _lastReading = last;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return; // The window is closing.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _lastReading = LastReading.None with { Text = "The folder with your readings could not be read." };
        }

        ShowStart();
        RefreshDiary(); // The last reading can say which car it is.
    }

    private void ShowStart()
    {
        ShowCarName();
        string? open = _loadedSession is null ? null : NameOfOpenRecording();
        List<string> cautions = [.. _lastReading.Cautions];
        if (_ownNotes is { IsValid: false })
        {
            cautions.Add("Your own car file has a mistake and is not used. Press 'Choose or correct the car' to see what is wrong.");
        }

        if (ProductionRules.Model.LimitErrors.Count > 0)
        {
            cautions.Add("Your own limits file has a mistake and is not used. Press 'Choose or correct the car' to see what is wrong.");
        }

        StartArea.Show(new StartState(
            CarWords() ?? _lastReading.Car,
            _lastReading.Recording?.Name,
            _lastReading.Text,
            cautions,
            ReadCar is null ? "This copy of the app cannot connect to a car. Double-click 'Install car app' in the project folder to get the one that can." : null,
            open ?? _lastReading.Recording?.Name));
    }

    /// <summary>The car that is chosen now, or null.</summary>
    private string? CarWords() => _car.Car?.Name
        ?? (string.Join(' ', new[] { _currentProfile.Manufacturer, _currentProfile.Model, _currentProfile.ModelYear?.ToString(System.Globalization.CultureInfo.InvariantCulture) }
            .Where(static part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } typed ? typed : null);

    private static bool IsSameFolder(string? one, string? other) =>
        one is not null && other is not null && string.Equals(one, other, SessionReference.PathComparison);
}
