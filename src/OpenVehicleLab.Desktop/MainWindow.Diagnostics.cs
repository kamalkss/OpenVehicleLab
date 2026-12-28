using System.Globalization;
using System.IO;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Baselines;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Desktop.Context;

namespace OpenVehicleLab.Desktop;

/// <summary>Connects the rule, calculated-signal and baseline views to the open recording and the local history.</summary>
public partial class MainWindow
{
    private void ConnectDiagnosticsViews()
    {
        ProductionRules.OpenEvidence = NavigateToOriginalEvidence;
        DerivedSignals.OpenEvidence = NavigateToOriginalEvidence;
        Baseline.OpenEvidence = NavigateToOriginalEvidence;
        Baseline.CompareRequested = async () => await CompareWithBaselineAsync().ConfigureAwait(true);
        Baseline.HealthyToggleRequested = ToggleHealthyMark;
        InitializeCheckUp();
        InitializeSchematics();
    }

    private void ShowRulesAndSignals(DiagnosticInvestigationReport report, SessionInspectionSnapshot? snapshot)
    {
        _checkUpSnapshot = snapshot; // The page is made when the rules report a change.
        CheckUpArea.BackButton.Visibility = System.Windows.Visibility.Collapsed;
        ProductionRules.Model.Show(report);
        DerivedSignals.Show(report);
    }

    /// <summary>Forgets an old comparison, because the recording, the car or the history may have changed.</summary>
    private void ShowBaselineState(IReadOnlyList<VehicleHistoryEntry> entries)
    {
        RefreshDiary();
        MarkTrendsStale();
        Baseline.Model.Clear();
        if (_loadedSession is not { } session || _currentReport.SessionId is null)
        {
            Baseline.ShowHealthyState(isMarked: false, canMark: false, "Open a recording first.");
            return;
        }

        if (!HealthyDesignation.IsCarNamed(_currentProfile))
        {
            Baseline.ShowHealthyState(isMarked: false, canMark: false, "Enter make, model and year of the car and apply the profile. Then this recording can be marked.");
            return;
        }

        string ownId = SessionReference.CreateHistoryAssociationEntryId(session.WorkspaceRoot, session.SessionId);
        Baseline.ShowStoredSlot(ownId, entries.FirstOrDefault(e => e.EntryId == ownId)?.GarageSlotId);
        bool marked = HealthyDesignation.IsMarked(entries, session, _currentProfile.ProfileId);
        string text = marked
            ? $"You marked '{session.SessionId}' as made while the car was healthy."
            : "Mark it only if the car had no known fault then. The app cannot check that.";
        if (session.Report.ReportedDtcs.Length > 0)
        {
            text += string.Create(CultureInfo.InvariantCulture, $" ⚠ It has {session.Report.ReportedDtcs.Length} fault code(s).");
        }

        Baseline.ShowHealthyState(marked, canMark: true, text);
    }

    private void ToggleHealthyMark()
    {
        if (_loadedSession is not { } session || !HealthyDesignation.IsCarNamed(_currentProfile))
        {
            return;
        }

        if (Baseline.Slot.Problem is { } slotProblem)
        {
            ShowError("Car Label Refused", slotProblem);
            return;
        }

        bool healthy = !Baseline.IsMarkedHealthy;
        ContextStorageOperationResult<VehicleHistoryEntry> result = DesktopContextStorageCoordinator.Execute(
            "Local Vehicle History",
            _historyStore.FilePath,
            () => HealthyDesignation.Set(_historyStore, session, _currentProfile.ProfileId, BuildVehicleSummaryText(), healthy, Baseline.Slot.SlotId));
        if (!result.Succeeded)
        {
            ShowError(result.ErrorTitle!, result.UserMessage!);
            return;
        }

        RefreshHistoryAndCompareUi();
        FooterStatusText.Text = healthy
            ? $"Marked '{session.SessionId}' as a healthy recording of '{_currentProfile.ProfileId}'."
            : $"Removed the healthy mark of '{session.SessionId}'.";
    }

    internal async Task CompareWithBaselineAsync()
    {
        if (_loadedSession is not { } session || _currentReport.SessionId is null)
        {
            ShowError("No Active Session", "Open a recording first, then compare it.");
            return;
        }

        if (Baseline.Slot.Problem is { } slotProblem)
        {
            ShowError("Car Label Refused", slotProblem);
            return;
        }

        // Every entry of the car, also of other labels, so that the table can say why they are left out.
        ContextStorageOperationResult<IReadOnlyList<VehicleHistoryEntry>> history = DesktopContextStorageCoordinator.Execute(
            "Local Vehicle History",
            _historyStore.FilePath,
            () => _historyStore.LoadForVehicle(_currentProfile.ProfileId));
        if (!history.Succeeded)
        {
            ShowError(history.ErrorTitle!, history.UserMessage!);
            return;
        }

        VehicleApplicabilityProfile profile = _currentProfile;
        VehicleDefinitionPack? definition = _activeVehicleDefinition;
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> open = SessionOpenerOverride
            ?? ((reference, cancel) => OpenForBaselineAsync(reference, profile, definition, cancel));
        await Baseline.Model.CompareAsync(
            session,
            HealthyDesignation.IsCarNamed(profile) ? profile.ProfileId : string.Empty,
            history.Value ?? [],
            open,
            _windowShutdownCts.Token,
            Baseline.Slot.SlotId).ConfigureAwait(true);
    }

    private static Task<LoadedDiagnosticSession> OpenForBaselineAsync(
        SessionReference reference, VehicleApplicabilityProfile profile, VehicleDefinitionPack? definition, CancellationToken cancellationToken)
    {
        SessionResolutionResult resolution = SessionWorkspaceResolver.Resolve(reference);
        return resolution is { IsResolved: true, ResolvedReference: { } found }
            ? DesktopSessionService.OpenSessionReadOnlyAsync(found.WorkspaceRoot!, found.SessionId, profile, manualDtcs: null, definition, cancellationToken)
            : throw new IOException(resolution.DiagnosticMessage);
    }
}
