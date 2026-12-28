using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Controls.Chrome;
using OpenVehicleLab.Desktop.Themes;
using AppTheme = OpenVehicleLab.Desktop.Themes.ThemeMode;

namespace OpenVehicleLab.Desktop;

/// <summary>Presentation of the window frame: header drop-downs, Monitor modes, the context strip and session facts.</summary>
public partial class MainWindow
{
    private const string ReplayMode = "MonitorModeReplayButton";
    private const string SimulatorMode = "MonitorModeSimulatorButton";
    private const string RawCanMode = "MonitorModeRawCanButton";
    private const string PhysicalMode = "MonitorModePhysicalButton";

    private readonly List<MonitorModeChoice> _monitorModes = [];
    private string _activeMode = ReplayMode;
    private DiagnosticInvestigationReport? _contextReport;
    private SessionInspectionSnapshot? _contextSnapshot;

    /// <summary><paramref name="Name"/> is registered on the window, so each segment can be found like a button.</summary>
    private sealed record MonitorModeChoice(string Name, SegmentItem Item, SessionContextMode Context, RoutedEventHandler? Click);

    private void InitializeMonitorModes()
    {
        _monitorModes.AddRange(
        [
            new(ReplayMode, new SegmentItem("Replay", AutomationName: "Monitor replay mode"), SessionContextMode.Replay, MonitorModeReplayButton_Click),
            new(SimulatorMode, new SegmentItem("Simulator", AutomationName: "Monitor simulator mode"), SessionContextMode.Simulator, MonitorModeSimulatorButton_Click),
            new(RawCanMode, new SegmentItem("Raw CAN", AutomationName: "Monitor raw CAN replay mode"), SessionContextMode.RawCan, MonitorModeRawCanButton_Click),
            new(
                PhysicalMode,
                new SegmentItem(
                    "Physical live (locked)",
                    ToolTip: "Physical serial ports, CAN TX, and vehicle connections remain locked until explicit G1–G5 owner approval.",
                    IsLocked: true,
                    AutomationName: "Physical live acquisition locked"),
                SessionContextMode.PhysicalLocked,
                Click: null),
        ]);
        ShowMonitorModes();
        ContextStrip.CompletenessClicked += (_, _) => MainTabs.SelectedItem = EvidenceTab;
    }

    /// <summary>For the opt-in car and bench builds, whose live mode takes the place of the locked segment.</summary>
    private void AddMonitorMode(string name, string label, SessionContextMode context, RoutedEventHandler click)
    {
        _monitorModes.RemoveAll(static choice => choice.Name == PhysicalMode);
        _monitorModes.Add(new MonitorModeChoice(name, new SegmentItem(label), context, click));
        ShowMonitorModes();
    }

    private void ShowMonitorModes()
    {
        foreach (string name in _monitorModes.Select(static choice => choice.Name).Append(PhysicalMode))
        {
            if (FindName(name) is not null)
            {
                UnregisterName(name);
            }
        }

        MonitorModeBar.Items = [.. _monitorModes.Select(static choice => choice.Item)];
        for (int i = 0; i < _monitorModes.Count; i++)
        {
            RegisterName(_monitorModes[i].Name, MonitorModeBar.Segments[i]);
            if (_monitorModes[i].Click is RoutedEventHandler click)
            {
                MonitorModeBar.Segments[i].Click += click;
            }
        }

        SelectMonitorMode(_activeMode);
    }

    /// <summary>Also called after a refused switch, so the bar goes back to what is really on screen.</summary>
    private void SelectMonitorMode(string name)
    {
        _activeMode = name;
        MonitorModeBar.SelectedIndex = _monitorModes.FindIndex(choice => choice.Name == name);
        ShowContext();
    }

    /// <summary>The strip describes what is on screen: a live preview on Monitor, the loaded session elsewhere.</summary>
    private void ShowContext()
    {
        if (ContextStrip is null)
        {
            return;
        }

        SessionContextMode mode = _monitorModes.Find(choice => choice.Name == _activeMode)?.Context ?? SessionContextMode.Replay;
        ContextStrip.Mode = mode;
        ContextStrip.UsesPlainWords = IsSimple;
        bool live = mode != SessionContextMode.Replay && ReferenceEquals(MainTabs.SelectedItem, MonitorTab);
        // The session line describes the loaded session, so it leaves with it. It holds only identifiers.
        SessionLine.Visibility = ShownWhen(!live && !IsSimple);
        BannerBorder.Visibility = ShownWhen(live || !IsSimple || _contextReport is not null || _manualDtcs.Count > 0);
        if (live)
        {
            bool simulator = mode == SessionContextMode.Simulator;
            ContextStrip.Origin = simulator ? EvidenceOrigin.Synthetic : EvidenceOrigin.Unknown;
            ContextStrip.Acquisition = simulator ? AcquisitionMethod.Generator : null;
            ContextStrip.Completeness = null;
            ContextStrip.CompletenessDetail = string.Empty;
            ContextStrip.WarningText = string.Empty;
            return;
        }

        SessionInspectionSnapshot? snapshot = _contextReport is null ? null : _contextSnapshot;
        ContextStrip.Origin = snapshot?.Provenance.Origin ?? EvidenceOrigin.Unknown;
        ContextStrip.Acquisition = snapshot?.Provenance.AcquisitionMethod;
        ContextStrip.Completeness = snapshot?.Completeness;
        ContextStrip.CompletenessDetail = snapshot is null ? string.Empty : DescribeLoss(snapshot);

        var warnings = new List<string>();
        if (_contextReport is { IsPartialAnalysis: true })
        {
            warnings.Add(StatusFor(
                $"PARTIAL ANALYSIS ({_contextReport.PartialAnalysisReason})", "Only a part of this recording could be analysed"));
        }

        if ((_contextReport is not null || IsSimple) && _manualDtcs.Count > 0)
        {
            warnings.Add(StatusFor(
                $"Manual/Pasted Overlay: {_manualDtcs.Count} code(s) (not from SQLite)", $"{_manualDtcs.Count} code(s) typed in by you, not read from the car"));
        }

        // "Physical" also covers the desk bench, which invents its values. Say which it is.
        if (snapshot?.Provenance.Origin == EvidenceOrigin.Physical)
        {
            warnings.Add("Source: " + ShareSafeSummary.DescribeSource(snapshot.Provenance));
        }

        ContextStrip.WarningText = string.Join("  •  ", warnings);
    }

    private static string DescribeLoss(SessionInspectionSnapshot snapshot)
    {
        var parts = new List<string>(snapshot.CompletenessReasons);
        if (snapshot.KnownLostCount > 0)
        {
            parts.Add($"{snapshot.KnownLostCount} lost");
        }

        if (snapshot.HasUnknownLoss)
        {
            parts.Add("unknown loss");
        }

        return string.Join(", ", parts);
    }

    /// <summary>The header chip, visible on every screen. <paramref name="linked"/> marks an open link to hardware.</summary>
    private void SetLinkChip(string state, string detail, bool linked)
    {
        LinkStateText.Text = state;
        LinkDetailText.Text = detail;
        LinkStateText.SetResourceReference(TextBlock.ForegroundProperty, linked ? "Fault" : "TealDeep");
        LinkStateChip.SetResourceReference(Border.BackgroundProperty, linked ? "CautionSoft" : "Surface");
        LinkStateChip.SetResourceReference(Border.BorderBrushProperty, linked ? "Fault" : "ControlLine");
        LinkStateChip.BorderThickness = new Thickness(linked ? 2 : 1);
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        ThemeService themes = ThemeService.ForApplication();
        AppTheme next = themes.Current == AppTheme.Light ? AppTheme.Dark : AppTheme.Light;
        themes.Apply(next);
        bool saved = themes.TrySavePreference(next);
        ShowThemeChoice(next, saved);
    }

    /// <summary>The button names the theme it switches to.</summary>
    private void ShowThemeChoice(AppTheme active, bool saved = true)
    {
        ThemeToggleButton.Content = active == AppTheme.Light ? "Dark" : "Light";
        ThemeToggleButton.ToolTip = (active == AppTheme.Light ? "Switch to the dark theme" : "Switch to the light theme")
            + (saved ? string.Empty : ". The choice could not be saved for next time.");
    }

    private void HeaderMenu_Opened(object? sender, EventArgs e)
    {
        if (sender is Popup { Child: Border { Child: Panel panel } })
        {
            panel.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }

    private void HeaderMenu_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || sender is not Popup { PlacementTarget: ToggleButton toggle })
        {
            return;
        }

        toggle.IsChecked = false;
        toggle.Focus();
        e.Handled = true;
    }

    private void HeaderMenu_ItemClick(object sender, RoutedEventArgs e)
    {
        OpenMenuButton.IsChecked = false;
        DemoMenuButton.IsChecked = false;
        CodesMenuButton.IsChecked = false;
    }

    /// <summary>The same identifiers as <c>SessionBannerText</c>, one labelled field each.</summary>
    private void ShowSessionFacts((string Label, string Value)[] facts)
    {
        SessionFacts.Children.Clear();
        foreach ((string label, string value) in facts)
        {
            if (value.Length == 0)
            {
                continue;
            }

            var field = new TextBlock { Margin = new Thickness(0, 1, 22, 1), FontSize = 12, ToolTip = value };
            var name = new System.Windows.Documents.Run($"{label}: ");
            name.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Muted");
            field.Inlines.Add(name);
            var fact = new System.Windows.Documents.Run(value) { FontWeight = FontWeights.SemiBold };
            fact.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink");
            field.Inlines.Add(fact);
            if (label == "Workspace")
            {
                field.MaxWidth = 420;
                field.TextTrimming = TextTrimming.CharacterEllipsis;
            }

            SessionFacts.Children.Add(field);
        }

        SessionFacts.Visibility = Visibility.Visible;
        SessionBannerText.Visibility = Visibility.Collapsed;
    }
}
