using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Desktop.LimitsStudio;

/// <summary>
/// The person's own limits of one car while they are edited. There is one row for every limit any rule declares, so a new
/// rule appears here by itself. Each filled row is checked by the same loader that reads the file.
/// </summary>
public sealed class LimitsStudioModel
{
    private const NumberStyles Number = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;

    private static readonly Dictionary<string, string> Hints = new(StringComparer.Ordinal)
    {
        ["max_cold_soak_difference"] = "Largest difference between the temperature sensors before a cold start.",
        ["min_warmup_rate"] = "Slowest rise of the coolant temperature that is still right while the engine warms.",
        ["max_coolant_temperature"] = "Highest coolant temperature that is still right.",
        ["max_trim_change"] = "Largest change of the total fuel correction between idle and a raised engine speed.",
        ["max_bank_difference"] = "Largest difference of the fuel correction between the two banks.",
        ["min_running_voltage"] = "Lowest supply voltage with the engine running.",
        ["max_running_voltage"] = "Highest supply voltage with the engine running.",
        ["max_voltage_spread"] = "Largest swing of the supply voltage in one recording with the engine running.",
        ["max_supply_drop"] = "Largest fall of the supply voltage that is still right.",
        ["max_pedal_throttle_difference"] = "Largest difference between the accelerator pedal and the throttle.",
        ["max_pedal_sensor_difference"] = "Largest difference between the two sensors of the accelerator pedal.",
        ["min_air_flow_index"] = "Lowest air flow value that fits this engine's speed and intake pressure.",
        ["max_air_flow_index"] = "Highest air flow value that fits this engine's speed and intake pressure.",
        ["min_switching_rate"] = "Slowest switching of the front oxygen sensor that is still right.",
        ["max_downstream_spread"] = "Largest voltage swing of the rear oxygen sensor with a warm engine.",
        ["max_wheel_difference"] = "Largest difference of one wheel speed from the other three.",
        ["max_lambda_tracking_error"] = "Largest gap between the wanted and the measured air-fuel ratio.",
        ["min_wideband_response_span"] = "Smallest movement the air-fuel sensor must show when the mixture changes.",
        ["max_catalyst_bank_temp_delta"] = "Largest temperature difference between the catalysts of the two banks.",
        ["max_hv_block_spread"] = "Largest voltage difference between the blocks of the hybrid battery.",
        ["max_hv_internal_resistance"] = "Highest internal resistance of a hybrid battery block.",
        ["max_egt_bank_delta"] = "Largest difference between the exhaust temperatures of the two banks.",
        ["max_dpf_temp"] = "Highest temperature at the particle filter.",
        ["max_dual_coolant_delta"] = "Largest difference between the two coolant temperature sensors.",
        ["max_key_on_map_baro_delta"] = "Largest difference between intake pressure and barometer with the engine off.",
    };

    private bool _filling;

    private LimitsStudioModel()
    {
        Rows =
        [
            .. ProductionRuleCatalog.All.SelectMany(static rule => rule.Thresholds.Select(limit => new LimitDraftRow(
                rule.RuleId, rule.DisplayName, limit.Name, limit.AllowedUnits, Hints.GetValueOrDefault(limit.Name, LimitDraftRow.FallbackHint)))),
        ];
        foreach (LimitDraftRow row in Rows)
        {
            row.PropertyChanged += (_, e) =>
            {
                if (!_filling && e.PropertyName != nameof(LimitDraftRow.ValidationError))
                {
                    Check();
                }
            };
        }
    }

    public event EventHandler? Changed;

    public IReadOnlyList<LimitDraftRow> Rows { get; }

    /// <summary>Why the saved file of this car could not be shown, or empty.</summary>
    public string LoadProblem { get; private set; } = string.Empty;

    public bool CanSave => Rows.Any(static r => !r.IsBlank) && Rows.All(static r => r.ValidationError.Length == 0);

    public string Summary
    {
        get
        {
            string[] wrong = Problems();
            int filled = Rows.Count(static r => !r.IsBlank);
            return wrong.Length > 0 ? string.Join(Environment.NewLine, wrong)
                : filled == 0 ? "No limit is filled in yet."
                : string.Create(CultureInfo.InvariantCulture, $"{filled} {(filled == 1 ? "limit is" : "limits are")} ready to save.");
        }
    }

    /// <summary>Blank rows, or the rows of the saved file when it loads cleanly.</summary>
    public static LimitsStudioModel Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var model = new LimitsStudioModel();
        if (!File.Exists(path))
        {
            return model;
        }

        RuleThresholdPackLoadResult saved = RuleThresholdPackLoader.LoadFromFile(path);
        if (!saved.IsValid)
        {
            model.LoadProblem = $"Your saved limits.json could not be read, so the rows are blank. Saving replaces it. {string.Join(" ", saved.Errors)}";
            return model;
        }

        model._filling = true;
        foreach (LimitDraftRow row in model.Rows)
        {
            if (saved.Pack.Thresholds.FirstOrDefault(t => t.RuleId == row.RuleId && t.ThresholdName == row.ThresholdName) is { } limit)
            {
                (row.ValueText, row.Unit, row.Source, row.Citation) =
                    (limit.Value.ToString(CultureInfo.InvariantCulture), limit.Unit, limit.Source, limit.Citation);
            }
        }

        model._filling = false;
        model.Check();
        return model;
    }

    /// <summary>Writes the filled rows. Nothing is written while a row is wrong or when no row is filled.</summary>
    public bool TrySave(string targetPath, out IReadOnlyList<string> errors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        Check();
        errors = Rows.All(static r => r.IsBlank)
            ? ["No limit is filled in. Use Clear limits to remove the saved file."]
            : Problems();
        if (errors.Count > 0)
        {
            return false;
        }

        try
        {
            RuleThresholdPackFileWriter.Write(targetPath, new([.. Rows.Where(static r => !r.IsBlank).Select(static r => Spec(r)!)]));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            errors = [ex is InvalidOperationException ? ex.Message : "The file could not be written."];
            return false;
        }
    }

    /// <summary>Removes the saved file and empties the rows.</summary>
    public bool TryClear(string targetPath, out IReadOnlyList<string> errors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        try
        {
            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors = ["The file could not be removed."];
            return false;
        }

        _filling = true;
        foreach (LimitDraftRow row in Rows)
        {
            (row.ValueText, row.Source, row.Citation) = (string.Empty, string.Empty, string.Empty);
        }

        _filling = false;
        LoadProblem = string.Empty;
        Check();
        errors = [];
        return true;
    }

    private static RuleThresholdSpec? Spec(LimitDraftRow row) =>
        decimal.TryParse(row.ValueText, Number, CultureInfo.InvariantCulture, out decimal value)
            ? new(row.RuleId, row.ThresholdName, value, row.Unit, row.Source.Trim(), row.Citation.Trim())
            : null;

    /// <summary>What is missing before the loader can even look at the row.</summary>
    private static string Missing(LimitDraftRow row) =>
        row.IsBlank ? string.Empty
        : string.IsNullOrWhiteSpace(row.ValueText) ? "Enter the number from the manual."
        : Spec(row) is null ? "The value must be a number, with a dot for decimals."
        : string.IsNullOrWhiteSpace(row.Source) ? "Say who published it (source)."
        : string.IsNullOrWhiteSpace(row.Citation) ? "Say where it is written, such as the manual and page (citation)."
        : string.Empty;

    /// <summary>A lowest and a highest of one rule belong together.</summary>
    private LimitDraftRow? Partner(LimitDraftRow row)
    {
        string? other = row.ThresholdName.StartsWith("min_", StringComparison.Ordinal) ? "max_" + row.ThresholdName[4..]
            : row.ThresholdName.StartsWith("max_", StringComparison.Ordinal) ? "min_" + row.ThresholdName[4..]
            : null;
        return Rows.FirstOrDefault(r => r.RuleId == row.RuleId && r.ThresholdName == other);
    }

    private string Verdict(LimitDraftRow row)
    {
        if (row.IsBlank || Missing(row) is { Length: > 0 })
        {
            return Missing(row);
        }

        ImmutableArray<RuleThresholdSpec> together = Partner(row) is { IsBlank: false } partner && Missing(partner).Length == 0
            ? [Spec(row)!, Spec(partner)!]
            : [Spec(row)!];
        try
        {
            RuleThresholdPackWriter.Write(new(together));
            return string.Empty;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    private string[] Problems() => [.. Rows.Where(static r => r.ValidationError.Length > 0).Select(static r => $"{r.RuleId} {r.ThresholdName}: {r.ValidationError}")];

    private void Check()
    {
        foreach (LimitDraftRow row in Rows)
        {
            row.ValidationError = Verdict(row);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
