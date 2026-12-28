using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace OpenVehicleLab.Core.Diagnostics.CarFiles;

/// <summary>
/// Reads the JSON files that describe a car. The check is strict: one mistake refuses the whole file, with a plain reason.
/// No file can hold a request, a connection setting or a limit: such names are unknown here and refused.
/// </summary>
public static class CarFileLoader
{
    public const string CarFormat = "ovl.car.v1";
    public const string FaultsFormat = "ovl.car-faults.v1";
    public const string SensorsFormat = "ovl.car-sensors.v1";
    public const string MyCarFormat = "ovl.my-car.v1";

    /// <summary>The name that common files use instead of a car.</summary>
    public const string CommonCar = "common";

    public const int MaxJsonBytes = 2 * 1024 * 1024;
    public const int MaxMyCarBytes = 256 * 1024;
    private const int MaxErrors = 20;
    private const int MaxItems = 2_000;

    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 8 };
    private static readonly string[] FactNames = ["market", "engine", "fuel", "cylinders", "transmission", "connection", "note"];

    public static CarFileResult<CarDescription> LoadCar(string json, string expectedCar) =>
        Read(json, MaxJsonBytes, CarFormat, expectedCar, ["name", "manufacturer", "model", "modelYear", "sources", "facts"], [], static (root, errors) =>
        {
            var sources = ReadSources(root, errors);
            var facts = ImmutableArray.CreateBuilder<CarFact>();
            foreach ((StrictJsonObject item, string where) in Objects(root, "facts", "Fact", errors, ["name", "value", "status", "sources"], []))
            {
                string name = item.Text("name");
                string status = item.Text("status");
                if (!FactNames.Contains(name))
                {
                    errors.Add($"{where}: '{StrictJsonObject.Shorten(name)}' is not a known fact.");
                }

                if (status is not ("expected" or "confirmed"))
                {
                    errors.Add($"{where}: status must be \"expected\" or \"confirmed\".");
                }

                facts.Add(new CarFact(
                    name, item.Text("value"), status == "confirmed" ? CarFactStatus.Confirmed : CarFactStatus.Expected,
                    Cited(item, where, sources, errors, required: true)));
            }

            NoRepeats(facts.Select(static f => f.Name), "Fact", errors);
            return new CarDescription(
                root.Text("car"), root.Text("name"), root.Text("manufacturer"), root.Text("model"), root.Number("modelYear", 1980, 2100), facts.ToImmutable());
        });

    public static CarFileResult<IReadOnlyList<DiagnosticKnowledgeEntry>> LoadFaults(string json, string expectedCar) =>
        Read<IReadOnlyList<DiagnosticKnowledgeEntry>>(json, MaxJsonBytes, FaultsFormat, expectedCar, ["version", "reviewStatus", "sources", "faults"], [], (root, errors) =>
        {
            var sources = ReadSources(root, errors);
            string version = root.Text("version");
            string review = root.Text("reviewStatus");
            var faults = ImmutableArray.CreateBuilder<DiagnosticKnowledgeEntry>();
            foreach ((StrictJsonObject item, string where) in Objects(
                root, "faults", "Fault", errors,
                ["code", "title", "meaning", "scope", "sources"],
                ["possibleCauses", "parts", "relatedSensors", "whenToTest", "supports", "speaksAgainst", "stillNeeded", "firstChecks", "safety"]))
            {
                string code = item.Text("code");
                DtcNamespace? space = NamespaceOf(code);
                if (space is null)
                {
                    errors.Add($"{where}: '{StrictJsonObject.Shorten(code)}' is not a fault code such as P0171.");
                }
                else if (space != DtcNamespace.SaeJ2012Standard && (expectedCar == CommonCar || space != DtcNamespace.ManufacturerSpecific))
                {
                    errors.Add($"{where}: {code} has no meaning that is the same for every car, so it cannot be here.");
                }

                faults.Add(new DiagnosticKnowledgeEntry(
                    code, space ?? DtcNamespace.Reserved, item.Text("title"), item.Text("meaning"), version, review, item.Text("scope"),
                    item.Texts("possibleCauses"), item.Texts("parts"), item.Texts("relatedSensors"), item.Texts("whenToTest"), item.Texts("supports"),
                    item.Texts("speaksAgainst"), item.Texts("stillNeeded"), item.Texts("firstChecks"), item.Texts("safety"),
                    Cited(item, where, sources, errors, required: true)));
            }

            NoRepeats(faults.Select(static f => f.Code), "Fault", errors);
            return faults.ToImmutable();
        });

    public static CarFileResult<IReadOnlyList<SensorInfo>> LoadSensors(string json, string expectedCar) =>
        Read<IReadOnlyList<SensorInfo>>(json, MaxJsonBytes, SensorsFormat, expectedCar, ["sources", "sensors"], [], static (root, errors) =>
        {
            var sources = ReadSources(root, errors);
            var sensors = ImmutableArray.CreateBuilder<SensorInfo>();
            foreach ((StrictJsonObject item, string where) in Objects(
                root, "sensors", "Sensor", errors, ["id", "name", "group"], ["meaning", "whyItMatters", "sources", "dataOrigin"]))
            {
                string? meaning = item.OptionalText("meaning");
                string? why = item.OptionalText("whyItMatters");
                sensors.Add(new SensorInfo(
                    item.Text("id"), item.Text("name"), item.Text("group"), meaning, why,
                    Cited(item, where, sources, errors, required: meaning is not null || why is not null),
                    Origin(item, where, errors)));
            }

            NoRepeats(sensors.Select(static s => s.SignalId), "Sensor", errors);
            return sensors.ToImmutable();
        });

    /// <summary>The name of an origin exactly as written in <see cref="DataOrigin"/>, never its number.</summary>
    private static DataOrigin Origin(StrictJsonObject item, string where, List<string> errors)
    {
        if (item.OptionalText("dataOrigin") is not { } text)
        {
            return DataOrigin.Unknown;
        }

        if (Enum.GetNames<DataOrigin>().Contains(text, StringComparer.Ordinal))
        {
            return Enum.Parse<DataOrigin>(text);
        }

        errors.Add($"{where}: '{StrictJsonObject.Shorten(text)}' is not a known dataOrigin.");
        return DataOrigin.Unknown;
    }

    /// <summary>Reads the person's own file.</summary>
    public static CarFileResult<MyCarNotes> LoadMyCarFile(string filePath, string expectedCar) =>
        BoundedJsonText.Read(filePath, MaxMyCarBytes, out string? error) is { } json ? LoadMyCar(json, expectedCar) : new(null, [error!]);

    public static CarFileResult<MyCarNotes> LoadMyCar(string json, string expectedCar) =>
        Read(json, MaxMyCarBytes, MyCarFormat, expectedCar, [], ["notes", "faults", "sensors"], static (root, errors) =>
        {
            var faults = ImmutableArray.CreateBuilder<OwnNote>();
            foreach ((StrictJsonObject item, string where) in Objects(root, "faults", "Fault", errors, ["code", "note"], []))
            {
                string code = item.Text("code");
                if (NamespaceOf(code) is null)
                {
                    errors.Add($"{where}: '{StrictJsonObject.Shorten(code)}' is not a fault code such as P0171.");
                }

                faults.Add(new OwnNote(code.ToUpperInvariant(), item.Text("note")));
            }

            var sensors = ImmutableArray.CreateBuilder<OwnNote>();
            foreach ((StrictJsonObject item, _) in Objects(root, "sensors", "Sensor", errors, ["id", "note"], []))
            {
                sensors.Add(new OwnNote(item.Text("id"), item.Text("note")));
            }

            NoRepeats(faults.Select(static n => n.Subject), "Fault", errors);
            NoRepeats(sensors.Select(static n => n.Subject), "Sensor", errors);
            return new MyCarNotes(root.Text("car"), root.OptionalText("notes"), faults.ToImmutable(), sensors.ToImmutable());
        });

    private static CarFileResult<T> Read<T>(
        string json, int maxBytes, string format, string expectedCar, string[] required, string[] optional, Func<StrictJsonObject, List<string>, T> read)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(json);
        if (string.IsNullOrWhiteSpace(json))
        {
            return new(null, ["The file is empty."]);
        }

        if (Encoding.UTF8.GetByteCount(json) > maxBytes)
        {
            return new(null, [BoundedJsonText.TooLarge(maxBytes)]);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, JsonOptions);
            var errors = new List<string>();
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("formatVersion", out JsonElement version)
                && (version.ValueKind != JsonValueKind.String || version.GetString() != format))
            {
                return new(null, [$"formatVersion must be \"{format}\"."]);
            }

            if (StrictJsonObject.Open(document.RootElement, "The file", errors, ["formatVersion", "car", .. required], optional) is not { } root)
            {
                return new(null, [.. errors.Take(MaxErrors)]);
            }

            if (root.Text("car") != expectedCar)
            {
                errors.Add($"The file must say \"car\": \"{expectedCar}\".");
            }

            T value = read(root, errors);
            return errors.Count == 0 ? new(value, []) : new(null, [.. errors.Take(MaxErrors)]);
        }
        catch (JsonException ex)
        {
            return new(null, [$"The file is not valid JSON (line {((ex.LineNumber ?? 0) + 1).ToString(CultureInfo.InvariantCulture)})."]);
        }
    }

    private static IEnumerable<(StrictJsonObject Item, string Where)> Objects(
        StrictJsonObject root, string list, string label, List<string> errors, string[] required, string[] optional)
    {
        int number = 0;
        foreach (JsonElement element in root.Items(list))
        {
            if (++number > MaxItems)
            {
                errors.Add($"The list {list} is longer than {MaxItems}.");
                yield break;
            }

            string where = $"{label} {number.ToString(CultureInfo.InvariantCulture)}";
            if (StrictJsonObject.Open(element, where, errors, required, optional) is { } item)
            {
                yield return (item, where);
            }
        }
    }

    private static Dictionary<string, DiagnosticSourceReference> ReadSources(StrictJsonObject root, List<string> errors)
    {
        var sources = new Dictionary<string, DiagnosticSourceReference>(StringComparer.Ordinal);
        foreach ((StrictJsonObject item, string where) in Objects(
            root, "sources", "Source", errors,
            ["id", "publisher", "title", "document", "read"], ["revision", "market", "appliesTo", "access", "claimType", "claim"]))
        {
            string Or(string name) => item.OptionalText(name) ?? string.Empty;
            var source = new DiagnosticSourceReference(
                item.Text("publisher"), item.Text("title"), item.Text("document"), Or("revision"), item.Text("read"),
                Or("market"), Or("appliesTo"), Or("access"), Or("claimType"), Or("claim"));
            if (!sources.TryAdd(item.Text("id"), source))
            {
                errors.Add($"{where}: this id is used twice.");
            }
        }

        return sources;
    }

    private static ImmutableArray<DiagnosticSourceReference> Cited(
        StrictJsonObject item, string where, Dictionary<string, DiagnosticSourceReference> sources, List<string> errors, bool required)
    {
        ImmutableArray<string> ids = item.Texts("sources");
        if (required && ids.IsEmpty)
        {
            errors.Add($"{where}: a source is missing.");
        }

        errors.AddRange(ids.Where(id => !sources.ContainsKey(id)).Select(id => $"{where}: the source '{StrictJsonObject.Shorten(id)}' is not in the list of sources."));
        errors.AddRange(ids.GroupBy(static id => id).Where(static g => g.Count() > 1).Select(_ => $"{where}: a source is named twice."));
        return [.. ids.Where(sources.ContainsKey).Select(id => sources[id])];
    }

    private static void NoRepeats(IEnumerable<string> names, string label, List<string> errors) =>
        errors.AddRange(names.GroupBy(static n => n, StringComparer.OrdinalIgnoreCase).Where(static g => g.Count() > 1)
            .Select(g => $"{label} '{StrictJsonObject.Shorten(g.Key)}' is given twice."));

    private static DtcNamespace? NamespaceOf(string code) =>
        ObdDtcParser.TryParseManual(code, out ParsedDiagnosticTroubleCode? parsed, out _) ? parsed!.Namespace : null;
}
