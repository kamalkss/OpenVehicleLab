using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;

namespace OpenVehicleLab.Desktop.Car.Wizard;

/// <summary>What the person does during a guided test, with the values as they come in. It asks the car nothing itself.</summary>
internal sealed class GuidedTestView : ScrollViewer
{
    private const string Everything = "Read everything";

    private readonly IReadOnlyList<GuidedTest> _tests;
    private GuidedTest[] _offered = [];
    private bool? _offeredFor;
    private readonly TextBlock _step = Line(FontWeights.SemiBold);
    private readonly TextBlock _instruction = Line(FontWeights.Normal);
    private readonly TextBlock _state = Line(FontWeights.Normal);
    private readonly TextBlock _values = Line(FontWeights.Normal);
    private GuidedTestRun? _run;
    private int _shownStep;

    public GuidedTestView(IReadOnlyList<GuidedTest> tests)
    {
        _tests = tests;
        AutomationProperties.SetName(Choice, "What to do");
        AutomationProperties.SetLiveSetting(_instruction, AutomationLiveSetting.Polite);
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _step.Focusable = true;
        Focusable = false;
        Visibility = Visibility.Collapsed;

        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        ConfirmButton.SetResourceReference(StyleProperty, "Primary");
        ConfirmButton.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(ConfirmButton);
        buttons.Children.Add(GiveUpButton);
        var page = new StackPanel { MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (UIElement part in new UIElement[] { _step, _instruction, _state, buttons, _values })
        {
            page.Children.Add(part);
        }

        Content = page;
        ConfirmButton.Click += (_, _) =>
        {
            _run?.Confirm();
            _step.Focus(); // The button goes away. Not to a button, so that a second press of Enter ends nothing.
            ConfirmButton.Visibility = Visibility.Collapsed;
        };
        GiveUpButton.Click += (_, _) => _run?.GiveUp();
    }

    internal ComboBox Choice { get; } = new() { MinWidth = 300, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8), Visibility = Visibility.Collapsed };

    internal Button ConfirmButton { get; } = new() { Content = "I did it" };

    internal Button GiveUpButton { get; } = new() { Content = "I could not do this" };

    /// <summary>Null for an ordinary reading.</summary>
    internal GuidedTest? Selected => Choice.SelectedIndex > 0 ? _offered[Choice.SelectedIndex - 1] : null;

    internal bool HasTests => _offered.Length > 0;

    /// <summary>Offers the tests that start as the engine is now.</summary>
    internal void Offer(bool engineRunning)
    {
        if (_offeredFor == engineRunning)
        {
            return;
        }

        _offeredFor = engineRunning;
        _offered = [.. _tests.Where(t => t.StartsWithEngineOff != engineRunning)];
        Choice.ItemsSource = _offered.Select(static t => t.Name).Prepend(Everything).ToArray();
        Choice.SelectedIndex = 0;
    }

    internal bool IsRunning => _run is not null;

    internal int StepNumber => _run?.StepNumber ?? 0;

    internal string StateText => _state.Text;

    internal void Begin(GuidedTestRun run)
    {
        (_run, _shownStep) = (run, 0);
        _values.Text = string.Empty;
        Visibility = Visibility.Visible;
        Show(TimeSpan.Zero);
    }

    internal void Follow(IReadOnlyList<(string Signal, decimal Value, long Stamp)> numbers, TimeSpan now)
    {
        if (_run is not { } run)
        {
            return;
        }

        foreach ((string signal, decimal value, long stamp) in numbers)
        {
            run.Offer(signal, value, stamp, now);
        }

        run.Advance(now);
        Show(now);
    }

    internal void End()
    {
        _run = null;
        Visibility = Visibility.Collapsed;
    }

    private void Show(TimeSpan now)
    {
        GuidedTestRun run = _run!;
        GuidedStep step = run.Step;
        if (_shownStep != run.StepNumber)
        {
            _shownStep = run.StepNumber;
            _step.Text = $"{run.Test.Name}: step {run.StepNumber} of {run.Test.Steps.Length}, {step.Name}";
            _instruction.Text = step.Instruction;
            UIElementAutomationPeer.FromElement(_instruction)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        _state.Text = run.Waiting ?? string.Create(CultureInfo.InvariantCulture, $"Holding: {run.Held.TotalSeconds:0} of {step.Duration.TotalSeconds:0} seconds.");
        ConfirmButton.Visibility = run.NeedsConfirm ? Visibility.Visible : Visibility.Collapsed;
        _values.Text = string.Join(Environment.NewLine, run.Test.Signals
            .Select(s => (Name: GuidedTestRun.NameOf(s), Value: run.Latest(s, now), Unit: GuidedTestRun.UnitOf(s)))
            .Where(static v => v.Value is not null)
            .Select(static v => string.Create(CultureInfo.InvariantCulture, $"{v.Name}: {v.Value:0.##} {v.Unit}")));
    }

    private static TextBlock Line(FontWeight weight) => new() { TextWrapping = TextWrapping.Wrap, FontWeight = weight, Margin = new Thickness(0, 4, 0, 4) };
}
