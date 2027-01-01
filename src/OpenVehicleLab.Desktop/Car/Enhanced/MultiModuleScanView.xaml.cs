using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>
/// The read-only G4 screen: a fault scan of several modules, polling of verified signals, or a dual-anchor trial. No button here gives the G4 permission: the person writes it into
/// the permission file from the copied details.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal partial class MultiModuleScanView : UserControl, IDisposable
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<MultiModuleAdapter>>> _search;
    private readonly Func<string> _workspace;
    private readonly Action<string, string> _openRecording;
    private readonly Action<string> _copy;
    private readonly MakeGroupPicker _family = new() { Visibility = Visibility.Visible, Width = 300, Margin = new Thickness(0, 0, 8, 8) };
    private readonly MultiModuleScanModel _model = new(CarBrandFamily.Generic);
    private readonly EnhancedSensorPollModel _sensors = new();
    private readonly DualAnchorTrialModel _trial = new();
    private string? _packPath;
    private CancellationTokenSource? _stop;
    private CarProfile _car = CarProfile.GenericObd;

    public MultiModuleScanView(
        Func<CancellationToken, Task<IReadOnlyList<MultiModuleAdapter>>> search,
        Func<string> workspace,
        Action<string, string> openRecording,
        Action<string> copy)
    {
        _search = search;
        _workspace = workspace;
        _openRecording = openRecording;
        _copy = copy;
        InitializeComponent();
        Choices.Children.Insert(0, _family);
        Start.SetResourceReference(StyleProperty, "Primary");
        Excluded.Text = "Never asked, for any make: the airbag modules (780, 715 / 77F, 737 / 73F, 18DA53F1), the Honda camera " +
            "(18DAB0F1), the broadcast address 7DF and the vehicle number (F190, F802). A module behind a gateway is asked only when it is listed here.";
        _family.SelectionChanged += (_, _) => _model.Choose((CarBrandFamily)_family.SelectedIndex);
        _model.Changed += () => Dispatcher.Invoke(ShowModules);
        Search.Click += (_, _) => Job = RunAsync("Searching. Nothing is connected…", FindAsync);
        Start.Click += (_, _) => Job = RunAsync("Reading. Keep the car parked. Stop if any warning lamp appears.", Mode.SelectedIndex switch
        {
            1 => PollAsync,
            2 => TrialAsync,
            _ => ScanAsync,
        });
        Anchor.ItemsSource = DualAnchorTrialModel.Anchors.Select(static a => a.Signal).ToArray();
        Anchor.SelectedIndex = 0;
        _sensors.Changed += () => Dispatcher.Invoke(ShowSignals);
        Mode.SelectionChanged += (_, _) => ShowMode();
        PackConfirmed.Click += (_, _) => LoadChosenPack();
        ChoosePack.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "Vehicle definition (*.json)|*.json|All files|*.*" };
            if (dialog.ShowDialog() == true)
            {
                LoadPack(dialog.FileName);
            }
        };
        Save.Click += (_, _) =>
        {
            var dialog = new SaveFileDialog { Filter = "Vehicle definition (*.json)|*.json", FileName = "verified-pack.json" };
            if (dialog.ShowDialog() == true)
            {
                SavePromoted(dialog.FileName);
            }
        };
        Stop.Click += (_, _) =>
        {
            Status.Text = "Stopping after the module being asked…";
            _stop?.Cancel();
        };
        Copy.Click += (_, _) => CopyDetails();
        AdapterList.SelectionChanged += (_, _) => ShowButtons();
        ShowModules();
        ShowButtons();
    }

    /// <summary>The scan became busy or idle.</summary>
    internal event Action? BusyChanged;

    internal Button SearchButton => Search;

    internal Button StartButton => Start;

    internal Button CopyButton => Copy;

    internal string BannerText => Banner.Text;

    internal string ExcludedText => Excluded.Text;

    internal string StatusText => Status.Text;

    internal IEnumerable<string> ModuleLines => _model.Rows.Select(static r => r.Text);

    internal IEnumerable<string> SignalLines => _sensors.Rows.Select(static r => r.Text);

    internal string ResultText => Result.Text;

    internal bool CanSavePromoted => Save.IsEnabled;

    /// <summary>0 is the fault scan, 1 the sensor polling, 2 the trial of one candidate.</summary>
    internal int SelectedMode { set => Mode.SelectedIndex = value; }

    internal bool ConfirmedPack
    {
        set
        {
            PackConfirmed.IsChecked = value;
            LoadChosenPack();
        }
    }

    internal void LoadPack(string path)
    {
        _packPath = path;
        LoadChosenPack();
    }

    internal void SavePromoted(string path)
    {
        try
        {
            _trial.SavePromoted(path);
            Status.Text = "Saved. Load this pack to poll the signal. Keep it private until you have checked it.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status.Text = ex.Message;
        }
    }

    internal int SelectedAdapter { set => AdapterList.SelectedIndex = value; }

    /// <summary>The search or scan that runs now, or the last one.</summary>
    internal Task Job { get; private set; } = Task.CompletedTask;

    internal bool IsBusy => _stop is not null;

    /// <summary>The car chosen beside this view. It sets the make group, which the person can change.</summary>
    internal CarProfile Car
    {
        set
        {
            _car = value;
            _family.SelectedIndex = (int)value.MakeGroup;
            LoadChosenPack();
        }
    }

    /// <summary>Ends a search or a scan and waits until its link is closed and its recording saved.</summary>
    internal Task ShutdownAsync()
    {
        _stop?.Cancel();
        return Job;
    }

    public void Dispose()
    {
        _ = ShutdownAsync();
        GC.SuppressFinalize(this);
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> work)
    {
        if (IsBusy)
        {
            return;
        }

        using var stop = new CancellationTokenSource();
        _stop = stop;
        Status.Text = message;
        ShowButtons();
        BusyChanged?.Invoke();
        try
        {
            await work(stop.Token);
        }
        catch (OperationCanceledException)
        {
            Status.Text = "Stopped.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status.Text = ex.Message;
        }
        finally
        {
            _stop = null;
            ShowButtons();
            BusyChanged?.Invoke();
        }
    }

    private async Task FindAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<MultiModuleAdapter> found = await _search(cancellationToken);
        AdapterList.ItemsSource = found;
        AdapterList.SelectedIndex = found.Count == 1 ? 0 : -1;
        Status.Text = found.Count == 0 ? "No adapter was found." : "Choose your adapter, then start the scan.";
    }

    private void LoadChosenPack()
    {
        _sensors.Clear();
        _trial.Clear();
        PackSummary.Text = string.Empty;
        if (_packPath is not null)
        {
            try
            {
                VehicleDefinitionValidationResult pack = EnhancedPack.Load(_packPath, _car, PackConfirmed.IsChecked == true);
                _sensors.Load(pack);
                _trial.Load(pack);
                PackSummary.Text = pack.ApplicabilitySummary;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PackSummary.Text = ex.Message;
            }
        }

        Candidate.ItemsSource = _trial.Candidates;
        Candidate.SelectedIndex = _trial.Candidates.Length == 1 ? 0 : -1;
        Result.Text = string.Empty;
        ShowSignals();
        ShowButtons();
    }

    private void ShowMode()
    {
        int mode = Mode.SelectedIndex;
        ScanPanel.Visibility = _family.Visibility = mode == 0 ? Visibility.Visible : Visibility.Collapsed;
        PackPanel.Visibility = mode == 0 ? Visibility.Collapsed : Visibility.Visible;
        Signals.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
        TrialPanel.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
        Start.Content = mode switch
        {
            1 => "Start read-only sensor polling",
            2 => "Start verification trial",
            _ => "Start read-only module scan",
        };
    }

    private void ShowSignals() => Signals.ItemsSource = _sensors.Rows.Select((row, index) =>
    {
        var box = new CheckBox { Content = row.Text, IsChecked = row.Included, IsEnabled = row.IsAskable && !IsBusy, Margin = new Thickness(0, 2, 0, 2) };
        box.Click += (_, _) => _sensors.Include(index, box.IsChecked == true);
        return box;
    }).ToArray();

    private async Task PollAsync(CancellationToken stop)
    {
        if (AdapterList.SelectedItem is not MultiModuleAdapter adapter || _sensors.Definition is not { } definition)
        {
            Status.Text = "Choose your adapter and a definition pack first.";
            return;
        }

        uint baud = Baud;
        string workspace = _workspace();
        _sensors.EngineRunning = EngineRunning.IsChecked == true;
        string session = await _sensors.RunAsync(
            token => adapter.OpenSensorsAsync(definition, baud, EnhancedSensorPollModel.SessionLimit, token),
            Scenario(adapter, _model.Family), workspace, stop);
        Status.Text = (_sensors.Problem.Length > 0 ? _sensors.Problem + " " : string.Empty) + $"Saved. {_sensors.Answers} values were read.";
        _openRecording(workspace, session);
    }

    private async Task TrialAsync(CancellationToken stop)
    {
        Result.Text = string.Empty;
        if (AdapterList.SelectedItem is not MultiModuleAdapter adapter || _trial.Definition is not { } definition
            || Candidate.SelectedItem is not VehicleSignalDefinition signal || Anchor.SelectedItem is not string anchor)
        {
            Status.Text = "Choose your adapter, a definition pack, one candidate and one standard value first.";
            return;
        }

        uint baud = Baud;
        string workspace = _workspace();
        _trial.EngineRunning = EngineRunning.IsChecked == true;
        string session = await _trial.RunAsync(
            token => adapter.OpenTrialAsync(definition, signal.SignalId, baud, DualAnchorTrialPlan.MaxTrialDuration, token),
            signal.SignalId, anchor, Scenario(adapter, _model.Family), workspace, stop);
        Result.Text = _trial.ResultText;
        Status.Text = (_trial.Problem.Length > 0 ? _trial.Problem + " " : string.Empty) + "Saved.";
        _openRecording(workspace, session);
    }

    private uint Baud => Speed.SelectedIndex == 1 ? 250_000u : 500_000u;

    private async Task ScanAsync(CancellationToken stop)
    {
        if (AdapterList.SelectedItem is not MultiModuleAdapter adapter)
        {
            Status.Text = "Search for your adapter and choose it first.";
            return;
        }

        CarBrandFamily family = _model.Family;
        uint baud = Baud;
        _model.EngineRunning = EngineRunning.IsChecked == true;
        _model.StandardContext = Context.IsChecked == true;
        string scenario = Scenario(adapter, family);
        string workspace = _workspace();
        string session = await _model.RunAsync(
            token => adapter.OpenAsync(family, baud, MultiModuleScanModel.SessionLimit, token), scenario, workspace, stop);
        int asked = _model.Rows.Count(static r => r.Status != MultiModuleScanStatus.Waiting);
        Status.Text = (_model.Problem.Length > 0 ? _model.Problem + " " : string.Empty) +
            $"Saved. {asked} of {_model.Rows.Count} modules were asked. A module without an answer may be absent or use another address.";
        _openRecording(workspace, session);
    }

    /// <summary>
    /// The chosen car's own name when the make group is its own, so that its car files apply. Otherwise the generic car
    /// with the chosen group.
    /// </summary>
    private string Scenario(MultiModuleAdapter adapter, CarBrandFamily family)
    {
        bool own = !_car.IsGeneric && family == _car.MakeGroup;
        CarProfile generic = CarProfile.GenericObd with { BrandFamily = family };
        try
        {
            return adapter.Profile(own ? _car : generic).ScenarioId;
        }
        catch (InvalidOperationException)
        {
            return adapter.Profile(generic).ScenarioId;
        }
    }

    private void CopyDetails()
    {
        try
        {
            if (AdapterList.SelectedItem is MultiModuleAdapter adapter && adapter.Permission() is { } request)
            {
                _copy(request.Details);
                Status.Text = "Copied. These details name your adapter: share them with nobody.";
            }
            else
            {
                Status.Text = "Search for your adapter and choose it first. An adapter without an identity cannot be allowed.";
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status.Text = ex.Message;
        }
    }

    private void ShowModules()
    {
        Modules.ItemsSource = _model.Rows.Select((row, index) =>
        {
            var box = new CheckBox { Content = row.Text, IsChecked = row.Included, IsEnabled = !IsBusy, Margin = new Thickness(0, 2, 0, 2) };
            box.Click += (_, _) => _model.Include(index, box.IsChecked == true);
            return box;
        }).ToArray();
    }

    private void ShowButtons()
    {
        Search.IsEnabled = Choices.IsEnabled = !IsBusy;
        Start.IsEnabled = Copy.IsEnabled = !IsBusy && AdapterList.SelectedItem is not null;
        Stop.IsEnabled = IsBusy;
        EngineRunning.IsEnabled = Context.IsEnabled = PackPanel.IsEnabled = Candidate.IsEnabled = Anchor.IsEnabled = !IsBusy;
        Save.IsEnabled = !IsBusy && _trial.Outcome?.Passed == true;
        ShowModules();
        ShowSignals();
    }
}
