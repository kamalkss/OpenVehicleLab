using OpenVehicleLab.Core.Diagnostics.SensorCards;

namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <summary>
/// Follows one test while the car is read. It is given the values and the time, and it sends nothing and opens nothing.
/// </summary>
public sealed class GuidedTestRun
{
    /// <summary>An older value says nothing about now.</summary>
    private static readonly TimeSpan ValueLasts = TimeSpan.FromSeconds(15);

    /// <summary>A step that is not done after this long beyond its own time will not be done.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(2);

    private const string Speed = "obd.vehicle_speed";

    private static readonly TimeSpan MarkEvery = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, (decimal Value, long Stamp, TimeSpan At)> _latest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<decimal>>[] _seen;
    private readonly List<GuidedMark> _marks = [];
    private TimeSpan? _last;
    private TimeSpan? _stepStart;
    private TimeSpan _first;
    private bool _confirmed;
    private bool _startChecked;
    private bool _complete;
    private string? _failed;

    public GuidedTestRun(GuidedTest test)
    {
        ArgumentNullException.ThrowIfNull(test);
        Test = test;
        _seen = [.. test.Steps.Select(static _ => new Dictionary<string, List<decimal>>(StringComparer.Ordinal))];
    }

    public GuidedTest Test { get; }

    /// <summary>What must be read: the values of the test, and the speed, because every test is for a parked car.</summary>
    public IReadOnlyList<string> Signals => [.. Test.Signals, Speed];

    /// <summary>Counted from 1.</summary>
    public int StepNumber { get; private set; } = 1;

    public GuidedStep Step => Test.Steps[StepNumber - 1];

    /// <summary>How long the current step has been held.</summary>
    public TimeSpan Held { get; private set; }

    /// <summary>Why the clock is not running, or null when it is.</summary>
    public string? Waiting { get; private set; }

    public bool NeedsConfirm => !IsOver && Step.NeedsConfirm && !_confirmed;

    public bool IsOver => _complete || _failed is not null;

    public decimal? Latest(string signalId, TimeSpan now) =>
        _latest.TryGetValue(signalId, out var known) && now - known.At <= ValueLasts ? known.Value : null;

    /// <param name="stamp">Changes with every new answer, so that one answer is counted once.</param>
    public void Offer(string signalId, decimal value, long stamp, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(signalId);
        if (IsOver || (_latest.TryGetValue(signalId, out var known) && known.Stamp == stamp))
        {
            return;
        }

        _latest[signalId] = (value, stamp, now);
        if (signalId == Speed && value > 0)
        {
            _failed = "The car moved. These tests are only for a parked car.";
            return;
        }

        if (!NeedsConfirm && Held >= Step.Settle && IsInRange(Step.While, now))
        {
            if (!_seen[StepNumber - 1].TryGetValue(signalId, out List<decimal>? values))
            {
                _seen[StepNumber - 1][signalId] = values = [];
            }

            values.Add(value);
        }
    }

    /// <summary>Moves the clock of the test on.</summary>
    public void Advance(TimeSpan now)
    {
        if (IsOver)
        {
            return;
        }

        TimeSpan passed = _last is { } last ? now - last : TimeSpan.Zero;
        _first = _last is null ? now : _first;
        _last = now;
        _stepStart ??= now;
        CheckStart(now);
        if (IsOver)
        {
            return;
        }

        if (NeedsConfirm)
        {
            Waiting = "Press 'I did it' when this is done.";
            _stepStart = now;
            return;
        }

        if (!IsInRange(Step.While, now))
        {
            Waiting = Latest(Step.While!.SignalId, now) is null
                ? $"Waiting for a value of {NameOf(Step.While.SignalId)}."
                : $"Waiting for {NameOf(Step.While.SignalId)} between {Step.While.Lowest:0} and {Step.While.Highest:0}.";
        }
        else
        {
            Waiting = null;
            Held += passed;
        }

        Mark(now);
        if (Test.EndsAbove is { } end && Latest(Test.Needs, now) >= end)
        {
            _complete = true;
        }
        else if (Held >= Step.Duration)
        {
            Next(now);
        }
        else if (now - _stepStart >= Step.Duration + Patience)
        {
            _failed = $"Step {StepNumber} was not finished. {Waiting}".TrimEnd();
        }
    }

    public void Confirm()
    {
        if (NeedsConfirm)
        {
            _confirmed = true;
        }
    }

    /// <summary>The person could not do this step.</summary>
    public void GiveUp()
    {
        if (!IsOver)
        {
            _failed = $"You said you could not do step {StepNumber}.";
        }
    }

    public GuidedTestResult Result(string carId, DateTimeOffset recordedUtc)
    {
        GuidedStepResult[] steps =
        [
            .. Test.Steps.Select((step, i) => new GuidedStepResult(
                step.Name,
                [
                    .. Test.Signals.Where(_seen[i].ContainsKey).Select(signal =>
                    {
                        List<decimal> values = _seen[i][signal];
                        return new GuidedValue(signal, NameOf(signal), UnitOf(signal), Math.Round(values.Average(), 2), values.Min(), values.Max(), values.Count);
                    }),
                ])),
        ];
        string? why = _failed
            ?? (!_complete ? "The reading ended before the test was finished."
                : steps.Any(s => (s.Values.FirstOrDefault(v => v.SignalId == Test.Needs)?.Count ?? 0) < 2) ? $"The car gave too few values for {NameOf(Test.Needs)}."
                : null);
        return new GuidedTestResult(Test.Id, carId, recordedUtc, why, [.. steps], [.. _marks]);
    }

    private void CheckStart(TimeSpan now)
    {
        if (!_startChecked && Test.Start is { } start && Latest(start.SignalId, now) is { } value)
        {
            _startChecked = true;
            if (value < start.Lowest || value > start.Highest)
            {
                _failed = Test.WrongStart;
            }
        }
    }

    private bool IsInRange(GuidedRange? range, TimeSpan now) =>
        range is null || (Latest(range.SignalId, now) is { } value && value >= range.Lowest && value <= range.Highest);

    private void Mark(TimeSpan now)
    {
        TimeSpan due = MarkEvery * _marks.Count;
        if (Test.EndsAbove is not null && now - _first >= due && Latest(Test.Needs, now) is { } value)
        {
            _marks.Add(new GuidedMark((int)due.TotalSeconds, value));
        }
    }

    private void Next(TimeSpan now)
    {
        if (StepNumber == Test.Steps.Length)
        {
            _complete = true;
            return;
        }

        StepNumber++;
        Held = TimeSpan.Zero;
        _confirmed = false;
        _stepStart = now;
    }

    /// <summary>The same name as on the sensor cards.</summary>
    public static string NameOf(string signalId) => SensorCardBuilder.NameOf(Pid(signalId));

    private static byte Pid(string signalId) => ElmOperationPolicy.PolledMeasurementOperations.First(o => o.OperationId == signalId).ExpectedParameterId!.Value;

    public static string UnitOf(string signalId) => !ObdPidCatalog.TryGet(Pid(signalId), out ObdPidDefinition? pid) ? ""
        : pid!.Unit switch
        {
            "degC" => "°C",
            "pct" => "%",
            string unit => unit,
        };
}
