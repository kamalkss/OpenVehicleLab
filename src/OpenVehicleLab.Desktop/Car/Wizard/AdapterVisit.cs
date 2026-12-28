using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Desktop.Car.Wizard;

/// <summary>What happens with the adapter during one visit, kept for the adapter report. It knows no screen and opens nothing.</summary>
internal sealed class AdapterVisit(string app, string system)
{
    public const string SearchStep = "Search";
    public const string CheckStep = "Check the adapter";
    public const string ConnectStep = "Connect to the car";
    public const string ReadStep = "Read the car";
    private const int MaxProblems = 12;

    private readonly List<string> _search = [];
    private readonly List<AdapterProblem> _problems = [];
    private string? _connection;
    private string? _name;
    private CheckNotes? _check;
    private AdapterCheck? _answer;
    private ElmLinkMeter? _reading;
    private IReadOnlyList<string> _readingNotes = [];

    /// <summary>Whether anything was tried yet.</summary>
    public bool HasContent => _search.Count + _problems.Count > 0;

    /// <summary>What usually helps when a step fails.</summary>
    public static string Next(string step) => step switch
    {
        SearchStep => "Switch Bluetooth on in Windows, or use a USB adapter. Then search again.",
        CheckStep => "Check that the adapter sits firmly and has power, with the ignition on. Close phone apps that use it. Unplug it for 10 seconds, then search again.",
        ConnectStep => "Check that the ignition is on and that the right car is chosen. Then check the adapter again.",
        _ => "Check that the adapter sits firmly and is not hot.",
    };

    public void SearchStarted() => _search.Clear();

    public void Searched(string route, AdapterSearch result)
    {
        int likely = result.Found.Count(static a => a.LooksLikeAdapter);
        _search.Add($"{route}: {result.Found.Count} found" +
            (likely > 0 ? $", {likely} with a name or service like an OBD adapter" : string.Empty) +
            (result.HiddenCount > 0 ? $", {result.HiddenCount} others gave no name" : string.Empty));
    }

    public void SearchFailed(string route, string reason)
    {
        _search.Add($"{route}: could not be searched");
        Failed(SearchStep, $"{route}: {reason}", Next(SearchStep));
    }

    /// <summary>Another adapter, so what was measured before does not belong to it.</summary>
    public void Chosen(string connection, string name)
    {
        _connection = connection;
        _name = name;
        _check = null;
        _answer = null;
        _reading = null;
        _readingNotes = [];
    }

    public CheckNotes BeginCheck()
    {
        _answer = null;
        return _check = new CheckNotes();
    }

    public void Checked(AdapterCheck answer) => _answer = answer;

    public ElmLinkMeter BeginReading()
    {
        _readingNotes = [];
        return _reading = new ElmLinkMeter();
    }

    /// <summary>What the app did by itself during the reading.</summary>
    public void Noted(IReadOnlyList<string> notes) => _readingNotes = notes;

    public void Failed(string step, string reason, string? next)
    {
        if (_problems.Count == MaxProblems)
        {
            _problems.RemoveAt(0);
        }

        _problems.Add(new AdapterProblem(step, reason, next));
    }

    public AdapterReport Build() => new()
    {
        App = app,
        System = system,
        Search = [.. _search],
        Connection = _connection,
        Detail = _check?.Detail,
        Name = _name,
        Claim = _answer?.Name,
        Chip = _answer?.Chip,
        Volts = _answer?.Volts,
        AutomaticTiming = _answer?.AdaptiveTiming,
        Check = _check?.Meter.Read(),
        Reading = _reading?.Read(),
        ReadingNotes = _readingNotes,
        Problems = [.. _problems],
    };
}
