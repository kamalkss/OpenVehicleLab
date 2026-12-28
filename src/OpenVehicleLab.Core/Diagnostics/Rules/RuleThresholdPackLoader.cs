using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>
/// Reads cited limits from a local file in the format ovl.rule-thresholds.v1. The check is strict on purpose: a typing error
/// must not switch a check off without a word, so one error refuses the whole file.
/// </summary>
public static class RuleThresholdPackLoader
{
    public const string FormatVersion = "ovl.rule-thresholds.v1";
    public const int MaxJsonBytes = 256 * 1024;
    private const int MaxErrors = 20;
    private static readonly string[] RootNames = ["formatVersion", "thresholds"];
    private static readonly string[] LimitNames = ["ruleId", "thresholdName", "value", "unit", "source", "citation"];
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow, MaxDepth = 8 };

    /// <summary>Errors never contain the folder, because they may end up in a shared report.</summary>
    public static RuleThresholdPackLoadResult LoadFromFile(string filePath)
    {
        string? json = BoundedJsonText.Read(filePath, MaxJsonBytes, out string? error);
        return json is null ? Refused(error!) : LoadFromJson(json);
    }

    public static RuleThresholdPackLoadResult LoadFromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Refused("The file is empty.");
        }

        if (Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
        {
            return Refused(BoundedJsonText.TooLarge(MaxJsonBytes));
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, JsonOptions);
            return Read(document.RootElement);
        }
        catch (JsonException ex)
        {
            return Refused($"The file is not valid JSON (line {((ex.LineNumber ?? 0) + 1).ToString(CultureInfo.InvariantCulture)}).");
        }
    }

    private static RuleThresholdPackLoadResult Read(JsonElement root)
    {
        var errors = new List<string>();
        if (!HasExactly(root, RootNames, "The file", errors))
        {
            return Refused([.. errors]);
        }

        if (Text(root, "formatVersion") != FormatVersion)
        {
            return Refused($"formatVersion must be \"{FormatVersion}\".");
        }

        JsonElement list = root.GetProperty("thresholds");
        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        {
            return Refused("The list \"thresholds\" has no limit.");
        }

        var limits = ImmutableArray.CreateBuilder<RuleThresholdSpec>();
        int number = 0;
        foreach (JsonElement item in list.EnumerateArray())
        {
            string where = $"Limit {(++number).ToString(CultureInfo.InvariantCulture)}";
            if (HasExactly(item, LimitNames, where, errors) && ReadLimit(item, where, errors) is { } limit)
            {
                limits.Add(limit);
            }
        }

        var pack = new RuleThresholdPack(limits.ToImmutable());
        if (errors.Count == 0)
        {
            CheckTogether(pack, errors);
        }

        return errors.Count == 0 ? new(pack, []) : Refused([.. errors]);
    }

    private static RuleThresholdSpec? ReadLimit(JsonElement item, string where, List<string> errors)
    {
        int before = errors.Count;
        foreach (string name in LimitNames.Where(static n => n != "value"))
        {
            if (string.IsNullOrWhiteSpace(Text(item, name)))
            {
                errors.Add($"{where}: {name} must be text and must not be empty.");
            }
        }

        JsonElement element = item.GetProperty("value");
        decimal value = 0m;
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDecimal(out value))
        {
            errors.Add($"{where}: value must be a number.");
        }

        return errors.Count > before ? null : new(
            Text(item, "ruleId")!, Text(item, "thresholdName")!, value, Text(item, "unit")!, Text(item, "source")!, Text(item, "citation")!);
    }

    /// <summary>Uses the same test as the rule engine, so a file that loads is a file that works.</summary>
    private static void CheckTogether(RuleThresholdPack pack, List<string> errors)
    {
        foreach ((string ruleId, string name) in pack.Thresholds.Select(static t => (t.RuleId, t.ThresholdName)).Distinct())
        {
            DiagnosticRuleMetadata? rule = ProductionRuleCatalog.All.FirstOrDefault(r => r.RuleId == ruleId);
            RuleThresholdRequirement? requirement = rule?.Thresholds.FirstOrDefault(t => t.Name == name);
            if (requirement is null)
            {
                errors.Add($"No rule uses a limit '{name}' for '{ruleId}'.");
            }
            else if (pack.Find(ruleId, requirement, out string? why) is not { } limit)
            {
                errors.Add($"{ruleId} {name}: {why}.");
            }
            else if (RuleThresholdPack.HighestFor(name) is { } highest
                && rule!.Thresholds.FirstOrDefault(t => t.Name == highest) is { } other
                && pack.Find(ruleId, other, out _) is { } top && limit.Value >= top.Value)
            {
                errors.Add($"{ruleId}: {name} must be below {highest}.");
            }
        }
    }

    private static bool HasExactly(JsonElement element, string[] names, string where, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{where} must be a JSON object.");
            return false;
        }

        int before = errors.Count;
        string[] found = [.. element.EnumerateObject().Select(static p => p.Name)];
        errors.AddRange(found.Except(names).Select(n => $"{where}: '{n}' is not a known name."));
        errors.AddRange(names.Except(found).Select(n => $"{where}: {n} is missing."));
        errors.AddRange(found.GroupBy(static n => n).Where(static g => g.Count() > 1).Select(g => $"{where}: '{g.Key}' is given twice."));
        return errors.Count == before;
    }

    private static string? Text(JsonElement element, string name) =>
        element.GetProperty(name) is { ValueKind: JsonValueKind.String } text ? text.GetString()!.Trim() : null;

    private static RuleThresholdPackLoadResult Refused(params string[] errors) =>
        new(RuleThresholdPack.Empty, [.. errors.Take(MaxErrors)]);
}
