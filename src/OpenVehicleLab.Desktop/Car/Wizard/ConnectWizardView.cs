using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Windows;
using System.Windows.Input;
using OpenVehicleLab.Desktop.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Desktop.Lifecycle;
using OpenVehicleLab.Desktop.Sensors;

namespace OpenVehicleLab.Desktop.Car.Wizard;

/// <summary>
/// One visit to the car in five pages. Every connection follows a click: Allow or Check adapter for the adapter, Start
/// reading for the car. The rules are in <see cref="ConnectWizardModel"/>; permission stays with the permission panel.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class ConnectWizardView : UserControl, IDisposable
{
    private static readonly string[] StepNames = ["Prepare", "Find", "Allow", "Read", "Results"];

    private readonly IReadOnlyList<IAdapterRoute> _routes;
    private readonly WizardHost _host;
    private readonly CancellationTokenSource _closing = new();
    private readonly TextBlock _steps = Text();
    private readonly TextBlock _title = Text();
    private readonly TextBlock _intro = Text();
    private readonly TextBlock _status = Text();
    private readonly TextBlock _note = Text();
    private readonly TextBlock _pc = Text();
    private readonly TextBlock _results = Text();
    private readonly TextBlock _bannerText = Text();
    private readonly Border _banner;
    private readonly StackPanel _prepare = new();
    private readonly StackPanel _find = new();
    private readonly RowDefinition _pageRow = new();
    private readonly RowDefinition _liveRow = new();
    private readonly ContentControl _live = new() { Focusable = false };
    private AcquisitionMonitor? _monitor;
    private int _marked;
    private bool _useCards;
    private AdapterRow? _adapter;
    private CancellationTokenSource? _stop;
    private Task _job = Task.CompletedTask;
    private bool _pcBlocks = true;
    private bool _closed;
    private bool _opening;
    private WizardPage? _shown;
    private AdapterVisit _visit = NewLog();
    private string _step = AdapterVisit.SearchStep;
    private string? _session;
    private GuidedTestResult? _testResult; // Of the reading now being made or just made.

    public ConnectWizardView(
        IReadOnlyList<IAdapterRoute> routes, PermissionPanel permission, WizardHost host, ReadingLimits? limits = null, IReadOnlyList<GuidedTest>? tests = null)
    {
        _routes = routes;
        _host = host;
        Permission = permission;
        Tests = new GuidedTestView(tests ?? GuidedTestCatalog.All);
        Tests.Choice.SelectionChanged += (_, _) => ShowPage();
        Model = new ConnectWizardModel(static () => DateTimeOffset.UtcNow, limits ?? ReadingLimits.Default);

        SetResourceReference(ForegroundProperty, "Ink");
        _steps.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _title.SetResourceReference(StyleProperty, "ScreenTitle");
        _title.Focusable = true;
        _title.TextWrapping = TextWrapping.Wrap;
        _status.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(Progress, "Reading time");
        AutomationProperties.SetName(Cars, "Car");
        AutomationProperties.SetName(Adapters, "Adapters found");
        _bannerText.Foreground = Brushes.White;
        _bannerText.FontWeight = FontWeights.Bold;
        _bannerText.Text = "CAR CONNECTED through the adapter, which is asking the car questions. Keep it parked. Press Stop before unplugging.";
        _banner = new Border { Child = _bannerText, Background = Brushes.Firebrick, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 8) };

        _prepare.Children.Add(new TextBlock { Text = "Which car?", Margin = new Thickness(0, 8, 0, 4) });
        _prepare.Children.Add(Cars);
        _prepare.Children.Add(MakeGroup);
        _prepare.Children.Add(Try250);
        _prepare.Children.Add(_pc);
        _find.Children.Add(Adapters);

        var page = new StackPanel { MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (UIElement element in new UIElement[] { _steps, _title, _banner, _intro, Tests.Choice, _prepare, _find, Permission, Progress, _results, _status, _note })
        {
            page.Children.Add(element);
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (Button button in new[]
        {
            StopButton, MarkButton, NextButton, RecheckButton, FindButton, UseButton, CheckButton, StartButton, CheckUpButton, SensorsButton, ExportButton, EngineButton,
            RepeatButton, FinishButton, NewVisitButton, SettingsButton, BackButton, CopyReportButton,
        })
        {
            button.Margin = new Thickness(0, 4, 8, 0);
            buttons.Children.Add(button);
        }

        IncludeName.VerticalAlignment = VerticalAlignment.Center;
        IncludeName.Margin = new Thickness(0, 4, 8, 0);
        buttons.Children.Add(IncludeName);

        foreach (Button primary in new[] { NextButton, FindButton, CheckButton, StartButton, CheckUpButton, NewVisitButton })
        {
            primary.SetResourceReference(StyleProperty, "Primary");
        }

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page };
        var body = new Grid();
        body.RowDefinitions.Add(_pageRow);
        body.RowDefinitions.Add(_liveRow);
        body.Children.Add(scroll);
        Grid.SetRow(_live, 1);
        body.Children.Add(_live);

        // The buttons are outside the scroll area, so Stop is in view at any size.
        var root = new DockPanel { Margin = new Thickness(14, 10, 14, 14) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(body);
        Content = root;

        Cars.ItemsSource = CarProfile.Selectable;
        Cars.SelectedItem = host.LastCar.Load();
        Cars.SelectionChanged += (_, _) =>
        {
            MakeGroup.ShowFor(Cars.SelectedItem as CarProfile);
            Try250.ShowFor(Cars.SelectedItem as CarProfile);
            ShowPage();
        };
        MakeGroup.ShowFor(Cars.SelectedItem as CarProfile);
        Try250.ShowFor(Cars.SelectedItem as CarProfile);
        Adapters.DisplayMemberPath = nameof(AdapterRow.Text);
        Adapters.SelectionChanged += (_, _) => ShowPage();
        Permission.Allowed += Check;
        Permission.SearchAgain = () =>
        {
            Model.Back();
            ShowPage();
            Find();
        };
        StopButton.Click += (_, _) => Stop();
        MarkButton.Click += (_, _) => Mark();
        NextButton.Click += (_, _) => Next();
        FindButton.Click += (_, _) => Find();
        UseButton.Click += (_, _) => UseAdapter();
        CheckButton.Click += (_, _) => Check();
        StartButton.Click += (_, _) => Start("Getting ready…", ReadCarAsync);
        CheckUpButton.Click += (_, _) => _host.ShowCheckUp();
        SensorsButton.Click += (_, _) => _host.ShowSensors();
        ExportButton.Click += async (_, _) => await _host.ExportReport();
        EngineButton.Click += (_, _) => ReadAgain(engineRunning: true);
        RepeatButton.Click += (_, _) => ReadAgain(Model.EngineRunning);
        FinishButton.Click += (_, _) => Go(Model.Finish);
        NewVisitButton.Click += (_, _) => NewVisit();
        CopyReportButton.Click += (_, _) => CopyReport();
        IncludeName.Checked += (_, _) => KeepReport();
        IncludeName.Unchecked += (_, _) => KeepReport();
        BackButton.Click += (_, _) => Go(Model.Back);
        SettingsButton.Click += (_, _) => OpenBluetoothSettings();
        RecheckButton.Click += async (_, _) => await LookAtPcAsync();
        IsVisibleChanged += async (_, now) =>
        {
            // Not before it is on screen: looking at the recording folder also creates it.
            if (now.NewValue is true && _pc.Text.Length == 0)
            {
                await LookAtPcAsync();
            }
        };
        ShowPage();
    }

    internal ConnectWizardModel Model { get; }

    /// <summary>The guided tests: the choice before a reading, and what to do during one.</summary>
    internal GuidedTestView Tests { get; }

    /// <summary>The one of the two "read again" buttons that the results page shows.</summary>
    internal Button RepeatOrEngine => Model.ShouldRepeat ? RepeatButton : EngineButton;

    internal PermissionPanel Permission { get; }

    internal ComboBox Cars { get; } = new() { MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left };

    internal MakeGroupPicker MakeGroup { get; } = new();

    internal Try250KbitOption Try250 { get; } = new();

    internal ListBox Adapters { get; } = new() { MaxHeight = 260, Margin = new Thickness(0, 8, 0, 8) };

    internal Button StopButton { get; } = new() { Content = "Stop" };

    internal Button MarkButton { get; } = new()
    {
        Content = "Mark event",
        ToolTip = "Marks this moment in the recording. Keyboard: Space.",
        Visibility = Visibility.Collapsed,
    };

    internal Button NextButton { get; } = new() { Content = "Next" };

    internal Button RecheckButton { get; } = new() { Content = "Check this PC again" };

    internal Button FindButton { get; } = new() { Content = "Find my adapter" };

    internal Button UseButton { get; } = new() { Content = "Use this adapter" };

    internal Button CheckButton { get; } = new() { Content = "Check adapter" };

    internal Button StartButton { get; } = new() { Content = "Start reading" };

    internal Button CheckUpButton { get; } = new() { Content = "See the check-up" };

    internal Button SensorsButton { get; } = new() { Content = "See sensors" };

    internal Button ExportButton { get; } = new() { Content = "Export report" };

    internal Button EngineButton { get; } = new() { Content = "Record with engine running" };

    internal Button RepeatButton { get; } = new() { Content = "Read again" };

    internal Button FinishButton { get; } = new() { Content = "Finish" };

    internal Button NewVisitButton { get; } = new() { Content = "Start a new visit" };

    internal Button BackButton { get; } = new() { Content = "Back" };

    internal Button SettingsButton { get; } = new() { Content = "Open Bluetooth settings" };

    internal Button CopyReportButton { get; } = new()
    {
        Content = "Copy adapter report",
        ToolTip = "Copies how the adapter answered, as text you can send. It holds no address, serial number, folder or recording name.",
    };

    internal CheckBox IncludeName { get; } = new() { Content = "Include the adapter's name" };

    internal ProgressBar Progress { get; } = new() { Height = 10, Margin = new Thickness(0, 6, 0, 6) };

    internal string TitleText => _title.Text;

    internal string StatusText => _status.Text;

    internal string NoteText => _note.Text;

    internal string ResultsText => _results.Text;

    internal string PcText => _pc.Text;

    internal AcquisitionMonitor? Monitor => _monitor;

    /// <summary>The live values as cards, from the last reading. Null when the window offers none.</summary>
    internal SensorCardsView? LiveCards { get; private set; }

    /// <summary>The search, check or reading that runs now, or the last one.</summary>
    internal Task Job => _job;

    internal bool IsBusy => _stop is not null;

    /// <summary>
    /// For the closing window: ends a search or a check, and waits until its link is closed. A recording is left to the
    /// window, which saves it as it does for every monitor.
    /// </summary>
    internal Task ShutdownAsync()
    {
        _closed = true;
        _closing.Cancel();
        return _job;
    }

    public void Dispose()
    {
        _ = ShutdownAsync();
        _monitor?.Dispose();
        GC.SuppressFinalize(this);
    }

    internal CarProfile? Car => Cars.SelectedItem is CarProfile car ? Try250.Apply(MakeGroup.Apply(car)) : null;

    private void Go(Action step)
    {
        step();
        Say(string.Empty);
        ShowPage();
    }

    internal async Task LookAtPcAsync()
    {
        PcState pc = await _host.ReadPc();
        IReadOnlyList<PcCheckLine> lines = ConnectWizardModel.CheckPc(pc);
        _pcBlocks = lines.Any(static l => l.Level == CheckLevel.Blocked);
        _pc.Text = Environment.NewLine + string.Join(Environment.NewLine, lines.Select(static l => l.Level switch
        {
            CheckLevel.Good => "OK: ",
            CheckLevel.Warning => "Note: ",
            _ => "Fix this first: ",
        } + l.Text));
        ShowPage();
    }

    private void Next()
    {
        if (Car is { } car && CanRead(car))
        {
            _host.LastCar.Save(car);
            Go(Model.Prepared);
        }
    }

    private void NewVisit()
    {
        _adapter = null;
        _visit = NewLog();
        _session = null;
        IncludeName.IsChecked = false;
        Adapters.ItemsSource = null;
        Permission.Show(null);
        _results.Text = string.Empty;
        Go(Model.StartOver);
        _ = LookAtPcAsync();
    }

    private void ReadAgain(bool engineRunning) => Go(() => Model.ReadAgain(engineRunning));

    private void Mark()
    {
        if (_monitor?.MarkEvent() == true)
        {
            MarkButton.Content = $"Mark event ({++_marked})";
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (MarkButton.IsVisible && MarkKey.IsPress(e))
        {
            Mark();
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    private void Stop()
    {
        Say("Stopping…");
        _stop?.Cancel();
        ShowPage();
    }

    private void Find() => Start($"Searching for about {BleRoute.SearchTime.TotalSeconds + 3:0} seconds. Nothing is connected…", async token =>
    {
        _step = AdapterVisit.SearchStep;
        _visit.SearchStarted();
        Adapters.ItemsSource = null;
        AdapterRow[][] found = await Task.WhenAll(_routes.Select(r => SearchAsync(r, token)));
        token.ThrowIfCancellationRequested();
        AdapterRow[] rows =
        [
            .. found.SelectMany(static r => r)
                .Where(static r => r.Adapter is not null)
                .OrderByDescending(static r => r.Adapter!.CanConnect)
                .ThenByDescending(static r => r.Adapter!.LooksLikeAdapter),
        ];
        Adapters.ItemsSource = rows;
        AdapterRow[] likely = [.. rows.Where(static r => r.Adapter is { CanConnect: true, LooksLikeAdapter: true })];
        string problems = string.Concat(found.SelectMany(static r => r).Where(static r => r.Adapter is null).Select(static r => Environment.NewLine + r.Text));
        if (likely is [var only])
        {
            Adapters.SelectedItem = only;
        }

        if (rows.Length == 0 && problems.Length == 0)
        {
            _visit.Failed(_step, "No adapter was found.", "It needs power from the car's socket, and no phone may be connected to it. Then search again.");
        }

        Say((rows.Length == 0
            ? "No adapter found. It needs power from the car's socket, and no phone may be connected to it. Then search again."
            : likely.Length == 1 ? "One device looks like an OBD adapter, and it is chosen. Make sure it is yours."
            : likely.Length > 1 ? "More than one device may be an OBD adapter. Choose yours."
            : "Nothing here clearly looks like an OBD adapter. Choose yours if you know its name or port. Devices of other people nearby are listed too.") + problems);
    });

    /// <summary>One way that does not work, for example with Bluetooth off, does not spoil the others.</summary>
    private async Task<AdapterRow[]> SearchAsync(IAdapterRoute route, CancellationToken token)
    {
        try
        {
            AdapterSearch search = await route.SearchAsync(token);
            _visit.Searched(route.Name, search);
            return [.. search.Found.Select(a => new AdapterRow($"{route.Name}: {a.Description}", a, route))];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            _visit.SearchFailed(route.Name, ex.Message);
            return [new AdapterRow($"{route.Name}: {ex.Message}", null, route)];
        }
    }

    private bool CanRead(CarProfile car) => !car.IsBlocked || _routes.Any(r => r.FindsProtocolFor(car));

    private bool Fits(AdapterRow row) => Car is { } car && (!car.IsBlocked || row.Route.FindsProtocolFor(car));

    private void UseAdapter()
    {
        if (Adapters.SelectedItem is not AdapterRow { Adapter: { CanConnect: true } adapter } row || !Fits(row))
        {
            return;
        }

        try
        {
            Permission.Car = Car?.Name ?? string.Empty;
            Permission.Show(adapter.Permission());
        }
        catch (OpenRefusedException ex)
        {
            Say(ex.Message);
            return;
        }

        _adapter = row;
        _visit.Chosen(row.Route.Name, adapter.Name);
        Permission.ClearRefusal();
        Go(Model.AdapterChosen);
    }

    private void Check() => Start("Connecting to the adapter. This can take up to a minute. Nothing is asked of the car…", CheckAsync);

    private async Task CheckAsync(CancellationToken token)
    {
        Permission.ClearRefusal();
        _step = AdapterVisit.CheckStep;
        AdapterCheck check = await _adapter!.Adapter!.CheckAsync(_visit.BeginCheck(), token);
        token.ThrowIfCancellationRequested();
        _visit.Checked(check);
        Model.AdapterChecked(check);
        Say(Model.CheckText);
    }

    private async Task ReadCarAsync(CancellationToken token)
    {
        if (Car is not { } car || !CanRead(car) || _adapter?.Adapter?.Reading is not { } reading || !Model.CanRead)
        {
            return;
        }

        if (Model.NeedsCheck)
        {
            Say("Checking the adapter and the car battery again…");
            await CheckAsync(token);
            if (!Model.CanRead)
            {
                return;
            }
        }

        _step = AdapterVisit.ConnectStep;
        _session = null;
        ElmLinkMeter meter = _visit.BeginReading();
        Tests.Offer(Model.EngineRunning);
        GuidedTest? test = Tests.Selected;
        GuidedTestRun? run = test is null ? null : new GuidedTestRun(test);
        AcquisitionMonitor monitor = NewMonitor(reading.Profile(car), car.Id);
        OpenRefusedException? refused = null;
        monitor.AsyncTransportFactory = async stop =>
        {
            try
            {
                return meter.Watch(await reading.OpenAsync(stop).ConfigureAwait(false));
            }
            catch (OpenRefusedException ex)
            {
                refused = ex;
                throw;
            }
        };

        Say("Connecting, then asking the car what it supports…");
        try
        {
            using (token.Register(monitor.Dispose)) // Stops a connection that is still being made.
            {
                await monitor.ConnectSimulatorAsync();
            }

            token.ThrowIfCancellationRequested();
            if (refused is not null)
            {
                throw refused;
            }

            if (!monitor.IsConnected)
            {
                throw new IOException(monitor.LifecycleController.GetSnapshot().LastError ?? "The car could not be connected.");
            }

            _host.LinkChanged(CarLinkState.ReadingCar);
            ShowPage();
            await RecordAsync(monitor, run, token);
        }
        finally
        {
            if (!_closed)
            {
                await DisconnectAsync(monitor);
            }
        }

        AcquisitionLifecycleSnapshot saved = monitor.LifecycleController.GetSnapshot();
        if (_closed || Model.Page != WizardPage.Results || saved.ActiveSessionId is not { } session || saved.ActiveWorkspaceRoot is not { } folder)
        {
            return;
        }

        _session = session;
        KeepReport();
        if (_testResult is { } measured)
        {
            _host.KeepGuidedResult?.Invoke(session, measured);
        }

        _opening = true; // Nothing is connected any more, so there is nothing to stop.
        Say("Opening the recording…");
        ShowPage();
        bool opened = false;
        try
        {
            SessionOverview? overview = await _host.OpenRecording(folder, session);
            _results.Text = Describe(overview);
            opened = overview is not null;
        }
        finally
        {
            _opening = false;
        }

        Say(string.Empty);

        // After a reading that did not end as planned, the reason and the advice on this page must be seen first.
        if (opened && !Model.ShouldRepeat && run is null)
        {
            _host.ShowCheckUp();
        }
    }

    private async Task RecordAsync(AcquisitionMonitor monitor, GuidedTestRun? run, CancellationToken token)
    {
        _testResult = null;
        _step = AdapterVisit.ReadStep;
        using var awake = new KeepAwake();
        if (run is null)
        {
            monitor.SelectAllChannels();
        }
        else
        {
            monitor.SelectOnly(run.Signals); // Fewer values, so each is read more often.
            Tests.Begin(run);
            ShowLiveValues();
        }

        var clock = Stopwatch.StartNew();
        _marked = 0;
        MarkButton.Content = "Mark event";
        await monitor.StartRecordingAsync();
        if (monitor.LifecycleController.GetSnapshot() is { ActiveSessionId: null } notStarted)
        {
            throw new IOException(notStarted.LastError ?? "The recording did not start. Nothing was saved.");
        }

        Show(MarkButton, true, true);
        // So that Space marks, and does not press whatever had the keyboard before.
        _title.Focus();
        ReadingEnd? end = null;
        while (monitor.IsRecording && !_closed)
        {
            if (run is not null)
            {
                Tests.Follow(monitor.LiveNumbers(), clock.Elapsed);
            }

            end = token.IsCancellationRequested ? ReadingEnd.Stopped
                : run is { IsOver: true } ? ReadingEnd.AllRead
                : Model.WhenToStop(clock.Elapsed, monitor.OneTimeReadsLeft, monitor.BatteryReading);
            // With the engine off a reading ends when everything is read once, which must not cut a test short.
            if (run is not null && end == ReadingEnd.AllRead && !run.IsOver)
            {
                end = null;
            }

            if (end is not null)
            {
                break;
            }

            ShowProgress(clock.Elapsed, monitor.OneTimeReadsLeft);
            await Task.WhenAny(monitor.ActiveRecordingTask ?? Task.CompletedTask, Task.Delay(TimeSpan.FromMilliseconds(250), token));
        }

        Show(MarkButton, false, false);
        if (_closed)
        {
            return;
        }

        Say("Saving the recording…");
        await monitor.StopRecordingAsync();
        await (monitor.ActiveRecordingTask ?? Task.CompletedTask);
        if (_closed)
        {
            return;
        }

        _visit.Noted(monitor.LinkNotes);
        AcquisitionLifecycleSnapshot last = monitor.LifecycleController.GetSnapshot();
        Model.ReadingEnded(!last.IsConnected ? ReadingEnd.LinkLost : end ?? ReadingEnd.EndedItself);
        if (!last.IsConnected)
        {
            _visit.Failed(_step, last.LastError ?? "The connection to the adapter was lost.", AdapterVisit.Next(_step));
        }

        _results.Text = EndWords(run, end) + (last.LastError is { } reason ? $"{Environment.NewLine}Reason: {reason}" : string.Empty);
    }

    /// <summary>How the reading ended. After a guided test its result comes first.</summary>
    private string EndWords(GuidedTestRun? run, ReadingEnd? end)
    {
        if (run is null || Car is not { } car)
        {
            return Model.EndText;
        }

        GuidedTestResult result = run.Result(car.Id, DateTimeOffset.UtcNow);
        _testResult = result;
        IReadOnlyList<GuidedTestResult> earlier = [];
        string notKept = string.Empty;
        if (_host.TestResults is { } store)
        {
            try
            {
                earlier = store.Load(car.Id, result.TestId);
                if (result.WhyInconclusive is null)
                {
                    store.Add(result);
                }
            }
            catch (Exception ex) when (ex is LocalContextStorageException or IOException or UnauthorizedAccessException)
            {
                notKept = Environment.NewLine + "This result could not be kept for later. " + ex.Message;
            }
        }

        string ending = end == ReadingEnd.AllRead
            ? (result.WhyInconclusive is null ? "The test is finished." : "The test ended.") + " The recording is marked INCOMPLETE, which is normal: what was read is saved."
            : Model.EndText;
        return string.Join(Environment.NewLine + Environment.NewLine, GuidedTestText.Describe(result, earlier), ending) + notKept;
    }

    /// <summary>Shown, and read out by a screen reader. The seconds of a reading are only shown.</summary>
    private void Say(string text)
    {
        _note.Text = string.Empty;
        Show(_status, text);
    }

    /// <summary>A small message below the status, which stays.</summary>
    private void Note(string text) => Show(_note, text);

    private static void Show(TextBlock line, string text)
    {
        line.Text = text;
        if (text.Length > 0)
        {
            UIElementAutomationPeer.FromElement(line)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void ShowProgress(TimeSpan elapsed, int? left)
    {
        Progress.Maximum = Model.LongestReading.TotalSeconds;
        Progress.Value = elapsed.TotalSeconds;
        string reads = left switch
        {
            null => "Reading fault codes.",
            0 => "Everything that is read once has been asked.",
            _ => $"{left} one-time reads left.",
        };
        _status.Text = string.Create(CultureInfo.InvariantCulture, $"Reading for {elapsed:m\\:ss}. {reads} It stops and saves by itself after at most {Model.LongestReading.TotalMinutes:0.#} minutes.");
    }

    private async Task DisconnectAsync(AcquisitionMonitor monitor)
    {
        try
        {
            await monitor.DisconnectSimulatorAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException)
        {
            Trace.TraceWarning($"Disconnecting the adapter reported: {ex.Message}");
        }

        monitor.Dispose(); // Closes the link in any case.
        _live.Content = null;
        Tests.End();
        _banner.Visibility = Visibility.Collapsed;
        _host.LinkChanged(CarLinkState.None);
    }

    /// <summary>Shows live values as cards instead of the technical screen. The reading itself is the same, and this may change while it runs.</summary>
    internal void UseCards(bool cards)
    {
        _useCards = cards;
        ShowLiveValues();
    }

    private void ShowLiveValues()
    {
        bool cards = _useCards && LiveCards is not null;
        if (LiveCards is not null)
        {
            LiveCards.Visibility = Visible(cards && !Tests.IsRunning);
        }

        if (_monitor is not null)
        {
            _monitor.Visibility = Visible(!cards && !Tests.IsRunning);
        }
    }

    private AcquisitionMonitor NewMonitor(ElmConnectionProfile profile, string car)
    {
        _monitor?.Dispose();
        var monitor = new AcquisitionMonitor(profile, transportFactory: null);
        monitor.HideCommands();
        _monitor = monitor;
        LiveCards = _host.NewCards?.Invoke(car);
        LiveCards?.Follow(monitor.LiveCards, car);
        var values = new Grid();
        values.Children.Add(monitor);
        if (LiveCards is not null)
        {
            values.Children.Add(LiveCards);
        }

        (Tests.Parent as Grid)?.Children.Remove(Tests);
        values.Children.Add(Tests);
        _live.Content = values;
        ShowLiveValues();
        _host.MonitorCreated(monitor);
        return monitor;
    }

    private string Describe(SessionOverview? overview)
    {
        var text = new StringBuilder(_results.Text).AppendLine().AppendLine();
        if (overview is null)
        {
            return text.Append("The recording is saved, but it could not be opened now. Open it from the list at the top of the window.").ToString();
        }

        if (overview.CarNote is { } car)
        {
            text.AppendLine("CHECK THE CAR CHOICE").AppendLine(car).AppendLine();
        }

        text.AppendLine("FAULT CODES");
        if (overview.Faults.Count == 0)
        {
            text.AppendLine(overview.FaultsNotRead.Count == 0
                ? "None returned. That does not prove that the car is healthy."
                : "None returned by the reads that worked. Not every kind was read, see below.");
        }

        foreach (string fault in overview.Faults)
        {
            text.AppendLine(fault);
        }

        text.AppendLine().AppendLine("WHAT WAS NOT READ");
        foreach (string kind in overview.FaultsNotRead)
        {
            text.AppendLine(kind);
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"Sensors: {overview.SensorsWithValue} with a value. {overview.SensorsWithoutValue} others gave none: this car does not offer them, or they were not read.");
        text.Append("ABS, airbag, body and other modules were not asked.");
        return text.ToString();
    }

    private static AdapterVisit NewLog() => new(AppVersion.Current, $"Windows {Environment.OSVersion.Version}");

    private string ReportText() => _visit.Build().Write(IncludeName.IsChecked == true);

    private void CopyReport()
    {
        try
        {
            _host.CopyText(ReportText());
            Note("The adapter report is copied. Paste it where you want it, and read it before you send it.");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Note("The report could not be copied, because another program is using the clipboard. Try again.");
        }
    }

    /// <summary>Export report adds the text to the files of this recording.</summary>
    private void KeepReport()
    {
        if (_session is { } session)
        {
            _host.KeepAdapterReport(session, ReportText());
        }
    }

    private void OpenBluetoothSettings()
    {
        try
        {
            Permission.OpenBluetoothSettings();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Say($"Windows settings could not be opened: {ex.Message}");
        }
    }

    private void Start(string busy, Func<CancellationToken, Task> work)
    {
        if (!IsBusy && !_closed)
        {
            _job = RunAsync(busy, work);
        }
    }

    /// <summary>Runs one job at a time. Stop and closing the window cancel it.</summary>
    private async Task RunAsync(string busy, Func<CancellationToken, Task> work)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _stop = stop;
        Say(busy);
        ShowPage();
        try
        {
            await work(stop.Token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && stop.IsCancellationRequested)
        {
            _visit.Failed(_step, "Stopped by hand before it finished.", null);
            Say("Stopped. Nothing is connected.");
        }
        catch (OpenRefusedException ex)
        {
            Say(ex.Message);
            Model.PermissionNeeded();
            Permission.ShowRefusal(ex.Reason);
            _visit.Failed(_step, ex.Message, Permission.AdviceText);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string next = AdapterVisit.Next(_step);
            _visit.Failed(_step, ex.Message, next);
            Say($"{ex.Message}{Environment.NewLine}{next}");
        }

        _stop = null;
        if (!_closed)
        {
            ShowPage();
        }
    }

    private void ShowPage()
    {
        WizardPage page = Model.Page;
        bool idle = !IsBusy;
        bool live = _live.Content is not null;
        int step = Math.Min((int)page, StepNames.Length - 1);
        _steps.Text = page == WizardPage.Done ? "Visit finished" : $"Step {step + 1} of {StepNames.Length}   " +
            string.Join("  ›  ", StepNames.Select((name, i) => i == step ? name.ToUpperInvariant() : name));
        (_title.Text, _intro.Text) = Words(page);
        _intro.Visibility = Visible(!live && _intro.Text.Length > 0);
        _prepare.Visibility = Visible(page == WizardPage.Prepare);
        _find.Visibility = Visible(page == WizardPage.Find && Adapters.Items.Count > 0);
        Permission.Visibility = Visible(page == WizardPage.Allow || (page == WizardPage.Done && Permission.IsAllowed));
        Permission.IsEnabled = Cars.IsEnabled = MakeGroup.IsEnabled = Try250.IsEnabled = Adapters.IsEnabled = idle;
        Tests.Offer(Model.EngineRunning);
        Tests.Choice.Visibility = Visible(page == WizardPage.Read && Tests.HasTests && !live);
        Tests.Choice.IsEnabled = idle;
        if (page == WizardPage.Read && Tests.Selected is { } chosen)
        {
            _intro.Text = chosen.Purpose + Environment.NewLine +
                "Only outdoors, in Park or neutral, with the handbrake on. Stay with the car. Then press Start reading. " + StopRule;
        }

        Progress.Visibility = _live.Visibility = Visible(live);
        _results.Visibility = Visible(page == WizardPage.Results);
        _banner.Visibility = Visible(live && _monitor?.IsConnected == true);
        // A guided test needs little room, so it stays right under the progress.
        _pageRow.Height = Tests.IsRunning ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        _liveRow.Height = live ? new GridLength(2, GridUnitType.Star) : new GridLength(0);

        StopButton.IsEnabled = !_opening && _stop is { IsCancellationRequested: false };
        Show(NextButton, page == WizardPage.Prepare, !_pcBlocks && Car is { } picked && CanRead(picked));
        Show(RecheckButton, page == WizardPage.Prepare, true);
        Show(FindButton, page == WizardPage.Find, idle);
        Show(UseButton, page == WizardPage.Find, idle && Adapters.SelectedItem is AdapterRow { Adapter.CanConnect: true } shown && Fits(shown));
        Show(SettingsButton, page == WizardPage.Find, idle);
        Show(CheckButton, page == WizardPage.Allow, idle && Permission.IsAllowed);
        Show(StartButton, page == WizardPage.Read, idle && Model.CanRead);
        Show(BackButton, page is WizardPage.Find or WizardPage.Allow or WizardPage.Read, idle);
        bool results = page == WizardPage.Results;
        Show(CheckUpButton, results, idle);
        Show(SensorsButton, results, idle);
        Show(ExportButton, results, idle);
        Show(EngineButton, results && !Model.VisitOver && !Model.ShouldRepeat, idle);
        Show(RepeatButton, results && !Model.VisitOver && Model.ShouldRepeat, idle);
        Show(FinishButton, results, idle);
        Show(NewVisitButton, page == WizardPage.Done, idle);
        Show(CopyReportButton, page != WizardPage.Prepare && _visit.HasContent, idle);
        IncludeName.Visibility = CopyReportButton.Visibility;
        IncludeName.IsEnabled = idle;

        if (_shown != page)
        {
            bool hadFocus = _shown is not null && IsKeyboardFocusWithin;
            _shown = page;
            if (hadFocus)
            {
                // The pressed button is gone. The new title is read out and Tab goes on from there.
                Dispatcher.BeginInvoke(() => _title.Focus(), DispatcherPriority.Input);
            }
        }
    }

    private (string Title, string Intro) Words(WizardPage page) => page switch
    {
        WizardPage.Prepare => ("Prepare the car",
            "Park outdoors on level ground, in Park or neutral, with the handbrake on. Nobody drives while the laptop is connected." + Environment.NewLine +
            "1. Ignition off. Plug the adapter into the car's OBD socket. Keep any cable away from the pedals." + Environment.NewLine +
            "2. Switch the ignition on. Leave the engine off."),
        WizardPage.Find => ("Find your adapter",
            "Close phone apps that use the adapter: most adapters accept only one connection. For a USB adapter, connect its cable to this PC first." + Environment.NewLine +
            "Searching connects to nothing." +
            (Car is { IsBlocked: true } ? Environment.NewLine + "For this car choose a Bluetooth LE or USB adapter. The app then looks for the car's connection type." : string.Empty)),
        WizardPage.Allow => ("Allow this adapter",
            "You decide whether the app may use this adapter and read this car. After Allow, the app checks the adapter and the battery voltage. It asks the car nothing yet."),
        WizardPage.Read when Model.EngineRunning => ("Read with the engine running",
            "Only outdoors, in Park or neutral, with the handbrake on. Start the engine and let it idle. Watch the temperature." + Environment.NewLine +
            "Then press Start reading. It reads for 10 minutes. " + StopRule),
        WizardPage.Read => ("Read the car",
            "Ignition on, engine off. Look at the dashboard now and remember which warning lamps are on." + Environment.NewLine +
            "Press Start reading. The app reads faults and every sensor the car supports, saves them and disconnects. It takes 2 to 5 minutes. " + StopRule),
        WizardPage.Results => (Model.VisitOver ? "This visit is over" : "Results", string.Empty),
        _ => ("Unplug the adapter",
            "1. Engine and ignition off." + Environment.NewLine +
            "2. Unplug the adapter from the car. If it stays in, it can drain the battery." + Environment.NewLine +
            "3. At the next start, check for new warning lamps." + Environment.NewLine +
            (Permission.IsAllowed ? "The permission ends by itself. You can also remove it now." : "There is no permission left for this adapter.")),
    };

    private const string StopRule = "Press Stop at once if a new warning lamp appears, the engine runs differently, or the adapter gets hot or smells.";

    private static void Show(Button button, bool visible, bool enabled)
    {
        button.Visibility = Visible(visible);
        button.IsEnabled = visible && enabled;
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private static TextBlock Text() => new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };

    /// <param name="Adapter">Null for a way that could not be searched.</param>
    private sealed record AdapterRow(string Text, FoundAdapter? Adapter, IAdapterRoute Route);
}
