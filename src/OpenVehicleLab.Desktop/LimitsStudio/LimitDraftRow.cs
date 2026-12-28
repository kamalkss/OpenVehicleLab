using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpenVehicleLab.Desktop.LimitsStudio;

/// <summary>One limit of one rule, as the person types it. Empty until they do: the app proposes no number.</summary>
public sealed class LimitDraftRow : INotifyPropertyChanged
{
    internal const string FallbackHint = "A limit this check needs. Take it from the repair manual of your car.";

    private string _valueText = string.Empty;
    private string _unit;
    private string _source = string.Empty;
    private string _citation = string.Empty;
    private string _validationError = string.Empty;

    internal LimitDraftRow(string ruleId, string ruleDisplayName, string thresholdName, IReadOnlyList<string> allowedUnits, string plainHint)
    {
        RuleId = ruleId;
        RuleDisplayName = ruleDisplayName;
        ThresholdName = thresholdName;
        AllowedUnits = allowedUnits;
        PlainHint = plainHint;
        _unit = allowedUnits[0];
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string RuleId { get; }

    public string RuleDisplayName { get; }

    public string ThresholdName { get; }

    public IReadOnlyList<string> AllowedUnits { get; }

    public string PlainHint { get; }

    public string Heading => $"{RuleId} · {RuleDisplayName}";

    public string ValueText
    {
        get => _valueText;
        set => Set(ref _valueText, value);
    }

    public string Unit
    {
        get => _unit;
        set => Set(ref _unit, value);
    }

    public string Source
    {
        get => _source;
        set => Set(ref _source, value);
    }

    public string Citation
    {
        get => _citation;
        set => Set(ref _citation, value);
    }

    /// <summary>What is wrong with this row, or empty.</summary>
    public string ValidationError
    {
        get => _validationError;
        internal set => Set(ref _validationError, value);
    }

    /// <summary>Nothing was typed. The unit alone does not count.</summary>
    internal bool IsBlank => string.IsNullOrWhiteSpace(ValueText) && string.IsNullOrWhiteSpace(Source) && string.IsNullOrWhiteSpace(Citation);

    private void Set(ref string field, string? value, [CallerMemberName] string name = "")
    {
        value ??= string.Empty;
        if (field != value)
        {
            field = value;
            PropertyChanged?.Invoke(this, new(name));
        }
    }
}
