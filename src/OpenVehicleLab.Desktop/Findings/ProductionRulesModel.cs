using System.Globalization;
using System.IO;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Desktop.Findings;

/// <summary>
/// What the production rules say about the open recording, with the cited limits the person loaded, or else the ones built
/// in for its car. Rules run on a worker thread and the answer about an older recording is thrown away. Use it from one thread.
/// </summary>
public sealed class ProductionRulesModel
{
    private const string NoLimits = "No limits loaded. Rules that need a cited limit stay off.";

    private readonly Func<VehicleApplicabilityProfile, RuleThresholdPack> _builtInFor;

    private DiagnosticInvestigationReport? _report;
    private RuleThresholdPack? _limits;
    private string _limitsName = string.Empty;
    private string? _limitsPath;
    private long _generation;

    private string? _status;

    public ProductionRulesModel()
        : this(static profile => CarKnowledge.For(profile).Limits)
    {
    }

    internal ProductionRulesModel(Func<VehicleApplicabilityProfile, RuleThresholdPack> builtInFor) => _builtInFor = builtInFor;

    public event EventHandler? Changed;

    /// <summary>The check that runs now, or a finished task.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>The report that is shown, and what the rules said about it with the limits in use.</summary>
    internal DiagnosticInvestigationReport? Report => _report;

    /// <summary>The cited limits the rules run with: the person's own file, or the built-in ones for this car.</summary>
    internal RuleThresholdPack? AppliedLimits => _limits ?? BuiltIn;

    internal ProductionRuleEvaluationResult? Result { get; private set; }

    public string Summary { get; private set; } = "No recording is open.";

    public IReadOnlyList<ProductionFindingRow> Findings { get; private set; } = [];

    /// <summary>Shown while the list is empty. An empty list is never a pass.</summary>
    public string FindingsNote => Findings.Count > 0
        ? string.Empty
        : "No rule reported anything. This is not a pass: see \"Not assessed and off\" for what was not checked.";

    public IReadOnlyList<RuleNotAssessedRow> NotAssessed { get; private set; } = [];

    public bool HasLimits => _limits is not null;

    /// <summary>The file of the limits in use, or null.</summary>
    internal string? LimitsPath => _limits is null ? null : _limitsPath;

    /// <summary>Which limits are in use and where they come from.</summary>
    public string LimitStatus => _status
        ?? (_report is null ? NoLimits
            : BuiltIn is { } pack ? $"Built-in cited limits: {Count(pack.Thresholds.Length, "limit")} for this car."
            : "No limits loaded, and the app has none built in for this car. Rules that need a cited limit stay off.");

    /// <summary>The limits that come with the app for the car of the open recording, or null.</summary>
    private RuleThresholdPack? BuiltIn => _report is { } report && _builtInFor(report.VehicleProfile) is { Thresholds.IsEmpty: false } pack ? pack : null;

    public IReadOnlyList<string> LimitErrors { get; private set; } = [];

    /// <summary>Shows a report. Loaded limits are used again only for the same car.</summary>
    public void Show(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (_limits is not null && _report is not null && _report.VehicleProfile.ProfileId != report.VehicleProfile.ProfileId)
        {
            _limits = null;
            LimitErrors = [];
            _status = $"'{_limitsName}' was removed because another car was chosen. {NoLimits}";
        }

        _report = report;
        long generation = ++_generation;
        Apply(report.ProductionRules);
        if ((_limits ?? BuiltIn) is { } used)
        {
            Summary = "Checking with the cited limits...";
            Pending = EvaluateAsync(report, used, generation);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Loads cited limits and runs the rules again. A refused file changes nothing but the messages.</summary>
    public async Task<bool> LoadLimitsAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string name = Path.GetFileName(path);
        string? car = _report?.VehicleProfile.ProfileId;
        RuleThresholdPackLoadResult result = await Task.Run(() => RuleThresholdPackLoader.LoadFromFile(path)).ConfigureAwait(true);
        if (car != _report?.VehicleProfile.ProfileId)
        {
            // Another car was opened while the file was read. These limits are not for it.
            return false;
        }

        LimitErrors = result.Errors;
        if (!result.IsValid)
        {
            _status = $"Refused: '{name}' was not loaded. " + (_limits is not null ? $"'{_limitsName}' stays in use."
                : BuiltIn is not null ? "The built-in cited limits are used instead."
                : "No limits are in use.");
            Changed?.Invoke(this, EventArgs.Empty);
            return false;
        }

        _limits = result.Pack;
        _limitsName = name;
        _limitsPath = path;
        int count = result.Pack.Thresholds.Length;
        _status = $"Your own limits.json. In use: '{name}', {Count(count, "cited limit")}. The app cannot check that they fit this car.";
        if (_report is { } report)
        {
            Pending = EvaluateAsync(report, _limits, ++_generation);
            await Pending.ConfigureAwait(true);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public async Task RemoveLimitsAsync()
    {
        _limits = null;
        LimitErrors = [];
        _status = null;
        if (_report is { } report)
        {
            Pending = EvaluateAsync(report, BuiltIn, ++_generation);
            await Pending.ConfigureAwait(true);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static string Count(int number, string what) =>
        string.Create(CultureInfo.InvariantCulture, $"{number} {what}{(number == 1 ? string.Empty : "s")}");

    private async Task EvaluateAsync(DiagnosticInvestigationReport report, RuleThresholdPack? limits, long generation)
    {
        ProductionRuleEvaluationResult result = await Task.Run(() => ProductionRuleEngine.Evaluate(report, limits)).ConfigureAwait(true);
        if (generation == _generation)
        {
            Apply(result);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Apply(ProductionRuleEvaluationResult? result)
    {
        Result = result;
        Summary = result?.Summary ?? "The rules did not run on this report.";
        Findings = [.. (result?.Findings ?? []).Select(f => ProductionFindingRow.From(f, _report?.SessionId))];
        NotAssessed = [.. (result?.NotAssessed ?? []).Select(entry => new RuleNotAssessedRow(
            entry.RuleId,
            ProductionRuleCatalog.All.FirstOrDefault(r => r.RuleId == entry.RuleId)?.DisplayName ?? entry.RuleId,
            result!.DisabledUnsourcedRules.Contains(entry.RuleId),
            entry.Reason,
            entry.MissingInputs.IsDefaultOrEmpty ? "-" : string.Join(", ", entry.MissingInputs),
            entry.SourceEcu ?? "-"))];
    }
}
