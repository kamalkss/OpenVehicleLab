using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Controls.Chrome;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Desktop.Start;
using OpenVehicleLab.Desktop.Themes;

namespace OpenVehicleLab.Desktop;

/// <summary>
/// The Simple and the Expert view of the same window. Simple hides pages, columns and identifiers, but never a warning. A
/// page that only Expert has can still be opened from Simple, and then there is a way back.
/// </summary>
public partial class MainWindow
{
    private readonly RecordingList _recordings = new();
    private ViewMode _view = ViewMode.Expert;
    private UiPreferences? _preferences;
    private TabItem? _cameFrom;

    internal ViewMode CurrentView => _view;

    private bool IsSimple => _view == ViewMode.Simple;

    /// <summary>In Simple the Monitor page is only there for a car, and for a recording that still runs.</summary>
    private bool SimpleNeedsMonitor => IsLiveCarMode || IsAnyMonitorRecording;

    private bool IsLiveCarMode => _monitorModes.Find(choice => choice.Name == _activeMode)?.Context == SessionContextMode.LiveCar;

    private void ShowView(ViewMode view)
    {
        _view = view;
        if (IsSimple)
        {
            _cameFrom = null;
            if (MainTabs.SelectedItem is TabItem page && !IsSimplePage(page))
            {
                MainTabs.SelectedItem = StartTab;
            }
        }

        foreach (TabItem page in MainTabs.Items)
        {
            page.Visibility = ShownWhen(!IsSimple || IsSimplePage(page));
        }

        ShowMonitorPage();
        RecordingLabel.Text = IsSimple ? "Recording" : "Session";
        MonitorModeArea.Visibility = ShownWhen(!IsSimple);
        foreach (UIElement part in new UIElement[]
        {
            OpenWorkspaceButton, OpenMenuButton, DemoMenuButton, ManualDtcLabel, ManualDtcInput, AddManualDtcButton, CodesMenuButton,
        })
        {
            part.Visibility = ShownWhen(!IsSimple);
        }

        CarText.Visibility = ShownWhen(IsSimple);
        ReturnBar.Visibility = ShownWhen(_cameFrom is not null);
        ReturnButton.Content = $"Back to {_cameFrom?.Header}";
        ViewModeButton.Content = IsSimple ? "Expert view" : "Simple view";
        ViewModeButton.ToolTip = IsSimple ? "Show every page and all technical details" : "Show only the pages and values most people need";
        ShowSimpleCarView();
        ShowSensors();
        ShowCarName();
        SyncWorkspaceSessionSelector(_activeWorkspace, _activeSessionReference);
        ShowContext();
    }

    private void ShowMonitorPage()
    {
        MonitorTab.Visibility = ShownWhen(!IsSimple || SimpleNeedsMonitor);
        MonitorTab.Header = IsSimple && IsLiveCarMode ? "Read my car" : "Monitor";
    }

    /// <summary>Implemented only in the build that can read a car.</summary>
    partial void ShowSimpleCarView();

    private bool IsSimplePage(TabItem page) =>
        ReferenceEquals(page, StartTab) || ReferenceEquals(page, CheckUpTab)
        || ReferenceEquals(page, MapTab) || ReferenceEquals(page, WikiTab) || ReferenceEquals(page, SensorTab) || ReferenceEquals(page, DiaryTab)
        || ReferenceEquals(page, TrendsTab)
        || (ReferenceEquals(page, MonitorTab) && SimpleNeedsMonitor);

    /// <summary>Called for every page change, so no link can lead to a page without a way back.</summary>
    private void FollowPage(SelectionChangedEventArgs e)
    {
        if (MainTabs.SelectedItem is not TabItem page)
        {
            return;
        }

        if (ReferenceEquals(page, StartTab))
        {
            RefreshStart();
        }

        RefreshDiary();
        RefreshTrends();

        if (!IsSimple)
        {
            return;
        }

        if (IsSimplePage(page))
        {
            ShowMonitorPage();
        }
        else
        {
            LookInExpert(e.RemovedItems.OfType<TabItem>().FirstOrDefault() ?? StartTab);
        }
    }

    /// <summary>Expert for one look. The person's own choice stays Simple.</summary>
    private void LookInExpert(TabItem from)
    {
        if (IsSimple)
        {
            _cameFrom = from;
            ShowView(ViewMode.Expert);
        }
    }

    private void ReturnButton_Click(object sender, RoutedEventArgs e) => ReturnToSimple();

    private void ReturnToSimple()
    {
        TabItem page = _cameFrom ?? (TabItem)MainTabs.SelectedItem;
        ShowView(ViewMode.Simple);
        MainTabs.SelectedItem = IsSimplePage(page) ? page : StartTab;
        ViewModeButton.Focus();
    }

    private void StayInExpertButton_Click(object sender, RoutedEventArgs e) => ChooseView(ViewMode.Expert);

    private void ViewModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cameFrom is not null)
        {
            ReturnToSimple();
            return;
        }

        ChooseView(IsSimple ? ViewMode.Expert : ViewMode.Simple);
    }

    private void ChooseView(ViewMode view)
    {
        _cameFrom = null;
        ShowView(view);
        if (_preferences?.TrySave(view) == false)
        {
            FooterStatusText.Text = "The choice of view could not be saved for next time.";
        }
    }

    private void ShowCarName() => CarText.Text = $"Car: {CarWords() ?? _lastReading.Car ?? "not chosen"}";

    /// <summary>What the person did, without folders and IDs when the view is Simple.</summary>
    private string StatusFor(string technical, string plain) => IsSimple ? plain : technical;

    private string NameOfOpenRecording() => _loadedSession is not { } open ? "nothing"
        : open.Snapshot is { } snapshot ? RecordingNames.Name(snapshot.Provenance, snapshot.CreatedUtc, DateTimeOffset.UtcNow)
        : open.SessionId;

    private void SyncWorkspaceSessionSelector(string? workspaceRoot, SessionReference? selectedReference)
    {
        _suppressSessionChange = true;
        try
        {
            SessionReference[] sessions = IsSimple
                ? [.. _recordings.Read([_carFolder, workspaceRoot], DateTimeOffset.UtcNow).Select(static r => r.Reference with { FriendlyName = r.Name })]
                : string.IsNullOrWhiteSpace(workspaceRoot) ? [] : [.. DesktopSessionService.ListSessionReferences(workspaceRoot)];
            string shown = IsSimple ? nameof(SessionReference.FriendlyName) : nameof(SessionReference.EffectiveDisplayLabel);
            SessionSelector.DisplayMemberPath = shown;
            SessionSelector.SetBinding(ToolTipProperty, new Binding($"SelectedItem.{shown}") { RelativeSource = RelativeSource.Self });
            SessionSelector.ItemsSource = sessions;
            SessionSelector.SelectedIndex = Array.FindIndex(sessions, session => session.HasSameIdentity(selectedReference));
        }
        finally
        {
            _suppressSessionChange = false;
        }
    }

    private static Visibility ShownWhen(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
}
