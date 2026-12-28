using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.CheckUp;

namespace OpenVehicleLab.Core.Diagnostics.SensorCards;

/// <summary>Turns the technical sensor table of a recording into cards. Values of a stored fault and test results are on the check-up.</summary>
public static class SensorCardBuilder
{
    private const byte Live = 0x01;
    private const byte MakersOwn = 0x22;
    private const byte FromFile = 0xFE;

    public static ImmutableArray<SensorCard> Build(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        DiagnosticSensorCatalogRow[] rows =
        [
            .. DiagnosticSensorCatalogBuilder.Build(report)
                .Where(static r => r.ServiceId is Live or FromFile || (r.ServiceId == MakersOwn && r.ObservationCount > 0))
                .GroupBy(static r => r.SignalId, StringComparer.Ordinal)
                .SelectMany(OnlyUseful),
        ];
        var modules = rows.GroupBy(static r => r.SignalId, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.Select(static r => r.SourceEcu).Distinct(StringComparer.Ordinal).Count(), StringComparer.Ordinal);
        return
        [
            .. rows.Select(row => Card(report, row, modules[row.SignalId] > 1))
                .OrderBy(static c => c.Group).ThenBy(static c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(static c => c.Module, StringComparer.Ordinal),
        ];
    }

    /// <summary>The <see cref="SensorCard.Key"/> of a row of the technical table.</summary>
    public static string KeyOf(DiagnosticSensorCatalogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return string.Join('|', row.SignalId, row.SourceEcu, row.ServiceId, row.ParameterDisplay, row.Unit, row.IsAnonymousEcu ? row.LatestAppendIndex : null);
    }

    public static SensorGroup GroupOf(string signalId, string? unit)
    {
        ArgumentNullException.ThrowIfNull(signalId);
        string system = DiagnosticSensorCatalogBuilder.ResolveVehicleSystem(signalId);
        return unit is "degC" or "degF" or "°C" or "°F" || signalId.Contains("_temp", StringComparison.Ordinal) ? SensorGroup.Temperature
            : signalId.StartsWith("obd.o2_sensor", StringComparison.Ordinal) || signalId == "obd.fuel_system_status" ? SensorGroup.Fuel
            : system switch
            {
                "Engine & Combustion" or "Ignition & Timing" or "Air Intake & Throttle" or "Lubrication" => SensorGroup.Engine,
                "Fuel Delivery & Injection" => SensorGroup.Fuel,
                "Electrical Power" => SensorGroup.Electrical,
                _ => SensorGroup.Other,
            };
    }

    /// <summary>The name of a live value.</summary>
    public static string NameOf(byte parameterId) => PlainWords.Item(parameterId);

    /// <summary>A module in plain words, such as "7E8, usually the engine".</summary>
    public static string ModuleName(string? address) => PlainWords.Module(address);

    /// <summary>An answer that is a state and not a number, in words, or null.</summary>
    public static string? StateInWords(DecodedDiagnosticMeasurement measurement)
    {
        ArgumentNullException.ThrowIfNull(measurement);
        return DiagnosticSensorCatalogBuilder.DescribeState(measurement);
    }

    public static string PlainUnit(string? unit) => unit switch
    {
        null or "-" or "state" or "count" => string.Empty,
        "degC" => "°C",
        "degF" => "°F",
        "deg" => "°",
        _ => unit,
    };

    /// <summary>Why a graph cannot be drawn, in plain words, or null when it can.</summary>
    public static string? WhyNoGraph(SignalChartProjection graph, bool hasNumbers)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return graph.EmptyReason is null ? null
            : !hasNumbers ? "This is not a number, so there is no graph."
            : graph.TimeAxisUnit == "no-time" ? "The file has no usable times, so there is no graph."
            : graph.TotalValidPoints == 1 ? "There is only one value to draw, so there is no graph."
            : "There are not enough values with a time for a graph.";
    }

    /// <summary>A module without a value says nothing new when another one has it, and one reason is enough.</summary>
    private static IEnumerable<DiagnosticSensorCatalogRow> OnlyUseful(IEnumerable<DiagnosticSensorCatalogRow> sameSensor)
    {
        DiagnosticSensorCatalogRow[] all = [.. sameSensor];
        return all.Any(HasValue)
            ? all.Where(HasValue)
            : all.OrderBy(static r => r.AvailabilityState switch
            {
                DiagnosticSensorAvailabilityState.Unavailable => 0,
                DiagnosticSensorAvailabilityState.Unsupported => 2,
                _ => 1,
            }).Take(1);
    }

    private static bool HasValue(DiagnosticSensorCatalogRow row) => row.ObservationCount > 0 && row.ValidityDisplay == "Valid";

    private static SensorCard Card(DiagnosticInvestigationReport report, DiagnosticSensorCatalogRow row, bool nameModule)
    {
        bool hasValue = HasValue(row);
        // An oxygen sensor row holds two numbers, so the card shows it in words.
        bool isNumber = hasValue && row.MinValueDisplay != "-" && !row.SignalId.StartsWith("obd.o2_sensor", StringComparison.Ordinal);
        SignalChartProjection graph = SignalChartProjection.Build(report, row);
        return new SensorCard(
            KeyOf(row),
            row.SignalId,
            Name(row),
            nameModule ? row.ServiceId == FromFile ? row.ParameterDisplay : PlainWords.Module(row.IsAnonymousEcu ? null : row.SourceEcu) : null,
            GroupOf(row.SignalId, row.Unit),
            hasValue ? isNumber ? row.ValueDisplay : InWords(row.ValueDisplay) : null,
            isNumber ? PlainUnit(row.Unit) : string.Empty,
            isNumber ? row.MinValueDisplay : null,
            isNumber ? row.MaxValueDisplay : null,
            hasValue ? Note(row) : null,
            hasValue ? null : WhyNoValue(report, row),
            graph,
            WhyNoGraph(graph, isNumber))
        {
            GraphOfPart = part => SignalChartProjection.Build(report, row, part),
        };
    }

    private static string Name(DiagnosticSensorCatalogRow row) => row switch
    {
        { SignalId: "obd.monitor_status" } => "Engine lamp and self-tests",
        { SignalId: "obd.fuel_system_status" } => "Fuel control",
        { ServiceId: Live, ParameterId: { } id } => PlainWords.Item(id),
        _ => row.DisplayName,
    };

    private static string InWords(string value) => value
        .Replace("Sys1: ", "System 1: ", StringComparison.Ordinal)
        .Replace(" | Sys2: ", ". System 2: ", StringComparison.Ordinal)
        .Replace(" | STFT ", ", fuel trim ", StringComparison.Ordinal)
        .Replace("lambda=", "lambda ", StringComparison.Ordinal)
        .Replace(" | ", ", ", StringComparison.Ordinal);

    private static string? Note(DiagnosticSensorCatalogRow row) =>
        row.AvailabilityDisplay.Contains("newest reply was damaged", StringComparison.Ordinal) ? "The newest answer was damaged. This is the last good value."
        : row.AvailabilityDisplay.Contains("newest reply had no value", StringComparison.Ordinal) ? "The newest answer had no value. This is the last good value."
        : row.AvailabilityDisplay.StartsWith("Car lists it as not supported", StringComparison.Ordinal) ? "The car says that it does not offer this, but it answered."
        : null;

    private static string WhyNoValue(DiagnosticInvestigationReport report, DiagnosticSensorCatalogRow row)
    {
        string reason = row.AvailabilityState switch
        {
            DiagnosticSensorAvailabilityState.Unsupported => PlainWords.Of(ReadAnswer.NotOffered),
            DiagnosticSensorAvailabilityState.SupportedUndecoded => "the car offers this, but the app cannot translate it",
            _ when row.ServiceId == FromFile => "the file has no usable value",
            _ when row.ObservationCount > 0 && row.ValidityDisplay == "Invalid" => PlainWords.Of(ReadAnswer.Damaged),
            _ when row.ParameterId is { } id && report.Answers is { } answers && answers.LiveAnswer(id) is var answer && !answer.HasFlag(ReadAnswer.Answered) =>
                PlainWords.Of(answer),
            _ => row.ObservationCount > 0 ? PlainWords.Of(ReadAnswer.NoAnswer) : "not asked",
        };
        return string.Create(CultureInfo.InvariantCulture, $"{char.ToUpperInvariant(reason[0])}{reason[1..]}.");
    }
}
