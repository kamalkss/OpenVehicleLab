using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.CarFiles;

/// <summary>Whether a fact about a car was checked on that car.</summary>
public enum CarFactStatus
{
    Expected,
    Confirmed,
}

/// <summary>One thing that is said about a car, with where it comes from.</summary>
public sealed record CarFact(string Name, string Value, CarFactStatus Status, ImmutableArray<DiagnosticSourceReference> Sources);

/// <summary>What a car.json file says. It is information only: it cannot choose a connection, add a request or unblock a car.</summary>
public sealed record CarDescription(
    string Id, string Name, string Manufacturer, string Model, int ModelYear, ImmutableArray<CarFact> Facts)
{
    public string? Fact(string name) => Facts.FirstOrDefault(f => f.Name == name)?.Value;
}

/// <summary>How a value is made. The standard does not say it, so it is this project's judgement for cars in general.</summary>
public enum DataOrigin
{
    Unknown,
    DirectPhysical,
    EcuFiltered,
    Calculated,
    EstimatedModelled,
    Commanded,
    LearnedAdaptation,
    StatusFlag,
    DiagnosticResult,
    Counter,
    Identification,
}

/// <summary>What a sensors.json file says about one sensor.</summary>
public sealed record SensorInfo(
    string SignalId, string Name, string Group, string? Meaning, string? WhyItMatters, ImmutableArray<DiagnosticSourceReference> Sources,
    DataOrigin Origin = DataOrigin.Unknown);

/// <summary>A remark the person wrote about a fault code or a sensor.</summary>
public sealed record OwnNote(string Subject, string Text);

/// <summary>What a my-car.json file says. It is always shown as the person's own words.</summary>
public sealed record MyCarNotes(string Car, string? Notes, ImmutableArray<OwnNote> Faults, ImmutableArray<OwnNote> Sensors)
{
    public string? ForFault(string code) => Faults.FirstOrDefault(n => string.Equals(n.Subject, code, StringComparison.OrdinalIgnoreCase))?.Text;

    public string? ForSensor(string signalId) => Sensors.FirstOrDefault(n => n.Subject == signalId)?.Text;
}

/// <summary>A car file that was read, or the reasons why it was refused. One mistake refuses the whole file.</summary>
public sealed record CarFileResult<T>(T? Value, ImmutableArray<string> Errors)
    where T : class
{
    public bool IsValid => Errors.IsEmpty && Value is not null;
}
