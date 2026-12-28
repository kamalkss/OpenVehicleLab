using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Baselines;
using OpenVehicleLab.Desktop.Context;
using OpenVehicleLab.Desktop.Sessions;
using System.Globalization;
using System.IO;

namespace OpenVehicleLab.Desktop;

/// <summary>The Trends page. It reads saved recordings of the chosen car, and only while the page is shown.</summary>
public partial class MainWindow
{
    private bool _trendsStale = true;

    private void WireTrends() => TrendsArea.OpenRecording = reference => _ = OpenTrendRecordingAsync(reference);

    /// <summary>Forgets the trends, because the recording, the car or the history may have changed.</summary>
    private void MarkTrendsStale()
    {
        _trendsStale = true;
        RefreshTrends();
    }

    private void RefreshTrends()
    {
        if (_trendsStale && !_isClosed && ReferenceEquals(MainTabs.SelectedItem, TrendsTab))
        {
            _trendsStale = false;
            _ = LoadTrendsAsync();
        }
    }

    internal async Task LoadTrendsAsync()
    {
        if (!HealthyDesignation.IsCarNamed(_currentProfile))
        {
            TrendsArea.Model.Clear("Enter make, model and year of the car and apply the profile. Then its recordings can be shown.");
            TrendsArea.Redraw();
            return;
        }

        VehicleApplicabilityProfile profile = _currentProfile;
        VehicleDefinitionPack? definition = _activeVehicleDefinition;
        ContextStorageOperationResult<IReadOnlyList<VehicleHistoryEntry>> history = DesktopContextStorageCoordinator.Execute(
            "Local Vehicle History", _historyStore.FilePath, () => _historyStore.LoadForVehicle(profile.ProfileId));
        if (!history.Succeeded)
        {
            TrendsArea.Model.Clear(history.UserMessage!);
            TrendsArea.Redraw();
            return;
        }

        Task loading = TrendsArea.Model.LoadAsync(
            history.Value ?? [],
            profile.ProfileId,
            Baseline.Slot.SlotId,
            _loadedSession?.Snapshot?.Provenance.Origin,
            SessionOpenerOverride ?? ((reference, cancel) => OpenForBaselineAsync(reference, profile, definition, cancel)),
            _windowShutdownCts.Token);
        TrendsArea.Redraw();
        await loading.ConfigureAwait(true);
        if (!_isClosed)
        {
            TrendsArea.Redraw();
        }
    }

    private async Task OpenTrendRecordingAsync(SessionReference reference)
    {
        if (!GuardNoActiveAcquisition("open a saved recording") || !await OpenSessionCoreAsync(reference).ConfigureAwait(true))
        {
            return;
        }

        SetMonitorMode(simulator: false);
        MainTabs.SelectedItem = MonitorTab;
    }
}
