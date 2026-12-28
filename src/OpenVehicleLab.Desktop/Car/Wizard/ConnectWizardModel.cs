using System.Globalization;
using OpenVehicleLab.Adapters.Wire;

namespace OpenVehicleLab.Desktop.Car.Wizard;

/// <summary>The pages in order. <see cref="Done"/> is the goodbye after the fifth.</summary>
internal enum WizardPage
{
    Prepare,
    Find,
    Allow,
    Read,
    Results,
    Done,
}

/// <summary>Why a reading ended.</summary>
internal enum ReadingEnd
{
    /// <summary>Everything that is read once was read, and the shortest time is over.</summary>
    AllRead,
    TimeUp,
    Stopped,

    /// <summary>The recording ended itself with the link still working, for example because the disk is full.</summary>
    EndedItself,
    LinkLost,

    /// <summary>With the engine off the car battery fell below <see cref="ConnectWizardModel.LowestVolts"/>.</summary>
    LowBattery,
}

internal enum CheckLevel
{
    Good,
    Warning,
    Blocked,
}

/// <summary>One line on the first page.</summary>
internal sealed record PcCheckLine(CheckLevel Level, string Text);

/// <summary>What the app sees about this PC. Null means that Windows did not say.</summary>
/// <param name="BatteryPercent">Null also for a PC without a battery.</param>
internal sealed record PcState(bool? BluetoothOn, int? BatteryPercent, bool? OnCharger, long? FreeBytes, string? FolderProblem);

/// <summary>How long one reading lasts.</summary>
internal sealed record ReadingLimits(TimeSpan OffAtLeast, TimeSpan OffAtMost, TimeSpan Running)
{
    public static ReadingLimits Default { get; } = new(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10));
}

/// <summary>The steps and safety rules of one visit to the car. It knows no screen and opens nothing.</summary>
internal sealed class ConnectWizardModel(Func<DateTimeOffset> clock, ReadingLimits limits)
{
    public const double LowestVolts = 11.0;
    private const int LossesThatEndTheVisit = 2;
    private const long LeastFreeBytes = 500L << 20;
    private const int LowBatteryPercent = 30;

    /// <summary>With the ignition on, the car battery goes down, so an old voltage says little.</summary>
    private static readonly TimeSpan CheckLasts = TimeSpan.FromMinutes(5);

    private AdapterCheck? _check;
    private DateTimeOffset _checkedAt;
    private int _losses;
    private ReadingEnd _end;
    private int _batteryNumber;
    private int _lowInARow;

    public WizardPage Page { get; private set; }

    /// <summary>Set by the person, before the engine is started.</summary>
    public bool EngineRunning { get; private set; }

    /// <summary>After a second lost link nothing is read any more in this visit.</summary>
    public bool VisitOver => _losses >= LossesThatEndTheVisit;

    /// <summary>Whether Start reading may be pressed. When <see cref="NeedsCheck"/> is also true, the adapter is checked first.</summary>
    public bool CanRead => Page == WizardPage.Read && !VisitOver;

    public bool NeedsCheck => _check is null || (!EngineRunning && clock() - _checkedAt > CheckLasts);

    /// <summary>How the last reading ended is a reason to do the same again.</summary>
    public bool ShouldRepeat => _end is ReadingEnd.LinkLost or ReadingEnd.EndedItself or ReadingEnd.Stopped;

    public TimeSpan LongestReading => EngineRunning ? limits.Running : limits.OffAtMost;

    public string CheckText => _check switch
    {
        null => string.Empty,
        { Volts: null } => "The adapter answered, but it cannot measure the car battery. Measure it with a meter: " +
            $"below {Volts(LowestVolts)} with the engine off, do not start.",
        { Volts: { } volts } when TooLow(volts) => $"The car battery has {Volts(volts)}. Below {Volts(LowestVolts)} with the engine off, reading does not start: " +
            "the car may not start afterwards. Switch the ignition off and charge the battery. Then press Check adapter.",
        { Volts: { } volts } => $"The adapter answered. Car battery: {Volts(volts)}.",
    };

    public string EndText
    {
        get
        {
            const string incomplete = " The recording is marked INCOMPLETE. That is normal when a reading is ended this way: what was read is saved and can be used.";
            string text = _end switch
            {
                ReadingEnd.AllRead => "Finished. Everything the app reads once was asked." + incomplete,
                ReadingEnd.TimeUp => "Finished. The time for one reading is over." + incomplete,
                ReadingEnd.Stopped => "You stopped the reading." + incomplete +
                    " If you stopped because of a warning lamp, a smell or a hot adapter, do not read again: press Finish.",
                ReadingEnd.LowBattery => $"The car battery fell below {Volts(LowestVolts)} with the engine off, so the app stopped the reading to " +
                    "protect it. What was read is saved. Switch the ignition off and charge the battery before reading again." + incomplete,
                ReadingEnd.EndedItself => "The recording ended by itself. What was read until then is saved, if the disk was not full.",
                _ => "The connection to the adapter was lost. The app does not connect again by itself." + incomplete +
                    (VisitOver
                        ? " This was the second time, and it was lost twice in one visit, so this visit is over. Switch the ignition off and unplug the adapter."
                        : " Check that the adapter sits firmly and is not hot. Then you can read once more."),
            };
            return text;
        }
    }

    public static IReadOnlyList<PcCheckLine> CheckPc(PcState pc) =>
    [
        pc.BluetoothOn switch
        {
            true => new(CheckLevel.Good, "Bluetooth is on."),
            false => new(CheckLevel.Warning, "Bluetooth is off. Switch it on in Windows, unless your adapter has a USB cable."),
            _ => new(CheckLevel.Warning, "This PC did not say whether it has Bluetooth. A USB adapter can still be used."),
        },
        pc switch
        {
            { OnCharger: true, BatteryPercent: not null } => new(CheckLevel.Warning, "The laptop is on its charger. Unplug it: the laptop should run on its own battery while it is connected to the car."),
            { BatteryPercent: { } low and < LowBatteryPercent } => new(CheckLevel.Warning, $"The laptop battery is at {low} %. Charge it first if you can."),
            { BatteryPercent: { } charge } => new(CheckLevel.Good, $"The laptop battery is at {charge} %."),
            _ => new(CheckLevel.Good, "This PC has no battery to check."),
        },
        pc switch
        {
            { FolderProblem: { } problem } => new(CheckLevel.Blocked, $"The recording folder cannot be used: {problem}"),
            { FreeBytes: { } few and < LeastFreeBytes } => new(CheckLevel.Blocked, $"Only {few >> 20} MB is free for the recording. Make at least {LeastFreeBytes >> 20} MB free."),
            { FreeBytes: { } free } => new(CheckLevel.Good, string.Create(CultureInfo.InvariantCulture, $"The recording folder is ready. {free / (double)(1L << 30):0.#} GB is free.")),
            _ => new(CheckLevel.Warning, "The recording folder is ready, but Windows did not say how much space is free."),
        },
    ];

    public void Prepared() => Move(WizardPage.Prepare, WizardPage.Find);

    public void AdapterChosen()
    {
        _check = null;
        Move(WizardPage.Find, WizardPage.Allow);
    }

    /// <summary>Goes on to reading, or stays at the check when the battery is too low.</summary>
    public void AdapterChecked(AdapterCheck check)
    {
        if (Page is WizardPage.Allow or WizardPage.Read)
        {
            _check = check;
            _checkedAt = clock();
            Page = check.Volts is { } volts && TooLow(volts) ? WizardPage.Allow : WizardPage.Read;
        }
    }

    public void PermissionNeeded() => Move(WizardPage.Read, WizardPage.Allow);

    /// <param name="oneTimeReadsLeft">Null while it is not known.</param>
    /// <param name="battery">The newest voltage of the car's supply and how many there have been, or null.</param>
    /// <returns>Null while the reading should go on.</returns>
    public ReadingEnd? WhenToStop(TimeSpan elapsed, int? oneTimeReadsLeft, (double Volts, int Number)? battery = null)
    {
        // Two readings in a row, so that one odd value does not end a reading.
        if (battery is { } newest && newest.Number != _batteryNumber)
        {
            _batteryNumber = newest.Number;
            _lowInARow = TooLow(newest.Volts) ? _lowInARow + 1 : 0;
        }

        return _lowInARow >= 2 ? ReadingEnd.LowBattery
        : elapsed >= LongestReading ? ReadingEnd.TimeUp
        : !EngineRunning && elapsed >= limits.OffAtLeast && oneTimeReadsLeft == 0 ? ReadingEnd.AllRead
        : null;
    }

    public void ReadingEnded(ReadingEnd end)
    {
        _end = end;
        _batteryNumber = _lowInARow = 0;
        if (end == ReadingEnd.LowBattery)
        {
            _check = null;
        }

        if (end == ReadingEnd.LinkLost)
        {
            _losses++;
            _check = null;
        }

        Move(WizardPage.Read, WizardPage.Results);
    }

    public void ReadAgain(bool engineRunning)
    {
        if (Page == WizardPage.Results && !VisitOver)
        {
            EngineRunning = engineRunning;
            Page = WizardPage.Read;
        }
    }

    public void Back()
    {
        if (Page is WizardPage.Find or WizardPage.Allow or WizardPage.Read)
        {
            Page--;
        }
    }

    public void Finish() => Page = WizardPage.Done;

    /// <summary>A new visit. Only the person can start one.</summary>
    public void StartOver()
    {
        Page = WizardPage.Prepare;
        EngineRunning = false;
        _check = null;
        _losses = 0;
    }

    private bool TooLow(double volts) => !EngineRunning && volts < LowestVolts;

    private void Move(WizardPage from, WizardPage to)
    {
        if (Page == from)
        {
            Page = to;
        }
    }

    // Cut, not rounded: 10.99 V must not be shown as 11.0 V.
    private static string Volts(double volts) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Floor((volts * 10) + 1e-6) / 10:0.0} V");
}
