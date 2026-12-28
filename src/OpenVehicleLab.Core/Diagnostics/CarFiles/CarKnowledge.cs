using System.Collections.Frozen;
using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Core.Diagnostics.CarFiles;

/// <summary>
/// What the built-in car files say, for one car or for cars in general. The files of the folder vehicle-profiles are put
/// inside this library when it is built, so every program shows the same words. It holds words and cited limits only: which
/// cars exist and how each may be read is decided by <see cref="CarProfile"/>.
/// </summary>
public sealed class CarKnowledge
{
    private const string RealCarScenario = "car-";
    private static readonly string[] AdapterRoutes = ["-bluetooth", "-ble", "-usb", "-j2534"];

    private readonly FrozenDictionary<string, DiagnosticKnowledgeEntry> _faults;
    private readonly FrozenDictionary<string, SensorInfo> _sensors;

    private CarKnowledge(CarDescription? car, IReadOnlyList<DiagnosticKnowledgeEntry> faults, IReadOnlyList<SensorInfo> sensors, RuleThresholdPack limits)
    {
        Car = car;
        Limits = limits;
        Faults = [.. faults];
        _faults = faults.ToFrozenDictionary(static f => f.Code, StringComparer.OrdinalIgnoreCase);
        _sensors = sensors.ToFrozenDictionary(static s => s.SignalId, StringComparer.Ordinal);
        Sensors = [.. sensors];
    }

    /// <summary>What is said about every car.</summary>
    public static CarKnowledge General { get; } = Load(CarFileLoader.CommonCar);

    /// <summary>The cars of <see cref="CarProfile.All"/>, in the same order.</summary>
    public static ImmutableArray<CarKnowledge> Cars { get; } = [.. CarProfile.All.Select(static c => Load(c.Id))];

    /// <summary>Null for <see cref="General"/>.</summary>
    public CarDescription? Car { get; }

    /// <summary>The explanations of this car's own file, without the general ones.</summary>
    public ImmutableArray<DiagnosticKnowledgeEntry> Faults { get; }

    /// <summary>The sensor words of this car's own file, without the general ones.</summary>
    public ImmutableArray<SensorInfo> Sensors { get; }

    /// <summary>
    /// The cited limits built in for this car, from <c>limits.json</c> of the general folder and of the car's own. Empty
    /// when there are none: a limit is only added when its public source was read.
    /// </summary>
    public RuleThresholdPack Limits { get; }

    /// <summary>The car's own limit replaces the general one for the same rule and name.</summary>
    internal static RuleThresholdPack Together(RuleThresholdPack general, RuleThresholdPack car) => new(
    [
        .. general.Thresholds.Where(g => !car.Thresholds.Any(c => c.RuleId == g.RuleId && c.ThresholdName == g.ThresholdName)),
        .. car.Thresholds,
    ]);

    /// <summary>The car with this profile, or <see cref="General"/> when it is not one of ours.</summary>
    public static CarKnowledge For(VehicleApplicabilityProfile? profile) =>
        profile is null ? General : Cars.FirstOrDefault(c => c.Car!.Id == profile.ProfileId) ?? General;

    /// <summary>The car a recording says it was read from, or null. A desk test with a pretend car is not a car.</summary>
    public static CarKnowledge? FromScenario(string? scenarioId)
    {
        if (scenarioId is null || !scenarioId.StartsWith(RealCarScenario, StringComparison.Ordinal))
        {
            return null;
        }

        // A reading through an adapter also names the way in, which is not part of the car.
        string id = scenarioId[RealCarScenario.Length..];
        return Cars.FirstOrDefault(c => id == c.Car!.Id || AdapterRoutes.Any(r => id == c.Car.Id + r));
    }

    /// <summary>The car with this make, model and year, or null.</summary>
    public static CarKnowledge? Match(string? manufacturer, string? model, int? year) => Cars.FirstOrDefault(c =>
        c.Car!.ModelYear == year
        && string.Equals(c.Car.Manufacturer, manufacturer, StringComparison.OrdinalIgnoreCase)
        && string.Equals(c.Car.Model, model, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The ID that is used now. Before the car files, the app made an ID from the typed make, model and year, and history was
    /// saved under it.
    /// </summary>
    internal static string CurrentId(string savedId) => savedId.Trim().ToLowerInvariant() switch
    {
        "honda-cr-v-2015" => CarProfile.HondaCrV.Id,
        "honda-civic-2008" => CarProfile.HondaCivic.Id,
        _ => savedId,
    };

    /// <summary>The car in the form the analysis uses. A file never makes a car count as verified.</summary>
    public VehicleApplicabilityProfile ToProfile() => Car is not { } car ? VehicleApplicabilityProfile.Unknown : new(
        car.Id, "1.0", car.Manufacturer, car.Model, car.ModelYear, car.Fact("market"), car.Fact("engine"), car.Fact("transmission"),
        diagnosticProtocol: car.Fact("connection") is { } connection ? $"{connection} (expected)" : null);

    /// <summary>This car's own entry, or else the general one. A maker's code only ever has an entry of its own car.</summary>
    public DiagnosticKnowledgeEntry? Lookup(string code, DtcNamespace space)
    {
        ArgumentNullException.ThrowIfNull(code);
        // A code written with its failure type, such as P0100-13, is filed under its first five characters.
        if (code is { Length: 8 } && code[5] == '-')
        {
            code = code[..5];
        }

        DiagnosticKnowledgeEntry? entry = _faults.GetValueOrDefault(code) ?? (ReferenceEquals(this, General) ? null : General._faults.GetValueOrDefault(code));
        return entry?.Namespace == space ? entry : null;
    }

    public FaultExplanation Explain(string code, DtcNamespace space) =>
        Lookup(code, space) is { } entry
            ? new(entry.Title, $"{entry.References[0].Publisher}: {entry.References[0].Title}")
            : new(space switch
            {
                DtcNamespace.ManufacturerSpecific => "The maker's own code: it has no generic meaning. Look it up in the maker's repair information.",
                DtcNamespace.SaeJ2012Standard => "No explanation is stored for this code.",
                _ => "Code group not recognised: no meaning is given.",
            }, null);

    public SensorInfo? Sensor(string signalId) =>
        _sensors.GetValueOrDefault(signalId) ?? (ReferenceEquals(this, General) ? null : General._sensors.GetValueOrDefault(signalId));

    private static CarKnowledge Load(string car) => new(
        car == CarFileLoader.CommonCar ? null : Built(car, "car.json", CarFileLoader.LoadCar),
        Built(car, "faults.json", CarFileLoader.LoadFaults),
        Built(car, "sensors.json", CarFileLoader.LoadSensors),
        car == CarFileLoader.CommonCar ? BuiltLimits(car) : Together(BuiltLimits(CarFileLoader.CommonCar), BuiltLimits(car)));

    private static RuleThresholdPack BuiltLimits(string car)
    {
        string name = $"vehicle-profiles/{car}/limits.json";
        using Stream? stream = typeof(CarKnowledge).Assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return RuleThresholdPack.Empty;
        }

        using var text = new StreamReader(stream);
        RuleThresholdPackLoadResult result = RuleThresholdPackLoader.LoadFromJson(text.ReadToEnd());
        return result.IsValid ? result.Pack : throw new InvalidOperationException($"The built-in car file {name} is wrong: {string.Join(" ", result.Errors)}");
    }

    private static T Built<T>(string car, string file, Func<string, string, CarFileResult<T>> load)
        where T : class
    {
        string name = $"vehicle-profiles/{car}/{file}";
        using Stream stream = typeof(CarKnowledge).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The built-in car file {name} is missing.");
        using var text = new StreamReader(stream);
        CarFileResult<T> result = load(text.ReadToEnd(), car);
        return result.Value ?? throw new InvalidOperationException($"The built-in car file {name} is wrong: {string.Join(" ", result.Errors)}");
    }
}
