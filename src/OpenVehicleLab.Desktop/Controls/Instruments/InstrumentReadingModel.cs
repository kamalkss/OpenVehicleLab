using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Desktop.Controls.Instruments;

/// <summary>
/// One reading as it may be shown. The constructor enforces the evidence truth table (docs/contracts/EVIDENCE.md,
/// section 2): only <see cref="InstrumentVisualState.Valid"/> and <see cref="InstrumentVisualState.Stale"/> carry a
/// value, so no other state can put a number on screen. Properties have no setters, so a <c>with</c> expression
/// cannot bypass the checks.
/// </summary>
internal sealed record InstrumentReadingModel
{
    public const string NoValue = "—";
    private const int MaxPreviewBytes = 4;

    public InstrumentReadingModel(
        InstrumentVisualState state,
        string label,
        string? formattedValue = null,
        string? unit = null,
        TimeSpan? age = null,
        ImmutableArray<byte> rawPayload = default)
    {
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown instrument state.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        bool carriesValue = state is InstrumentVisualState.Valid or InstrumentVisualState.Stale;
        if (carriesValue && !IsRealValue(formattedValue))
        {
            throw new ArgumentException($"A {state} reading needs a value.", nameof(formattedValue));
        }

        if (!carriesValue && formattedValue is not null)
        {
            throw new ArgumentException($"A {state} reading must not carry a value.", nameof(formattedValue));
        }

        if ((state == InstrumentVisualState.Stale) != age.HasValue)
        {
            throw new ArgumentException("An age belongs to a Stale reading, and every Stale reading needs one.", nameof(age));
        }

        if (age is TimeSpan elapsed)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero, nameof(age));
        }

        if ((state == InstrumentVisualState.Undecoded) == rawPayload.IsDefaultOrEmpty)
        {
            throw new ArgumentException("Raw bytes belong to an Undecoded reading, and it needs at least one.", nameof(rawPayload));
        }

        State = state;
        Label = label;
        FormattedValue = formattedValue;
        Unit = unit ?? string.Empty;
        AgeLabel = age is TimeSpan staleFor ? $"Stale • {FormatAge(staleFor)}" : string.Empty;
        DisplayValue = state == InstrumentVisualState.Undecoded ? Preview(rawPayload) : formattedValue ?? NoValue;
        AccessibleName = Describe(age);
    }

    public InstrumentVisualState State { get; }

    public string Label { get; }

    /// <summary>Null unless the state is Valid or Stale.</summary>
    public string? FormattedValue { get; }

    public string Unit { get; }

    /// <summary>Empty unless the state is Stale.</summary>
    public string AgeLabel { get; }

    /// <summary>The text for the value slot: the value, the raw bytes, or <see cref="NoValue"/>.</summary>
    public string DisplayValue { get; }

    /// <summary>The whole reading as one sentence for screen readers.</summary>
    public string AccessibleName { get; }

    private static bool IsRealValue(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value != NoValue
        && !(double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && !double.IsFinite(number));

    private static string Preview(ImmutableArray<byte> payload)
    {
        string shown = string.Join(' ', payload.Take(MaxPreviewBytes).Select(static b => $"0x{b:X2}"));
        return payload.Length > MaxPreviewBytes ? shown + " …" : shown;
    }

    private static string FormatAge(TimeSpan age)
    {
        double seconds = Math.Round(age.TotalSeconds, 1, MidpointRounding.AwayFromZero);
        if (seconds < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{seconds:0.0}s");
        }

        var whole = TimeSpan.FromSeconds(Math.Floor(seconds));
        return whole.TotalHours < 1
            ? string.Create(CultureInfo.InvariantCulture, $"{whole.Minutes}m {whole.Seconds:00}s")
            : string.Create(CultureInfo.InvariantCulture, $"{(long)whole.TotalHours}h {whole.Minutes:00}m");
    }

    private string Describe(TimeSpan? age)
    {
        string value = Unit.Length == 0 ? DisplayValue : $"{DisplayValue} {Unit}";
        return State switch
        {
            InstrumentVisualState.Valid => $"{Label}: {value}, valid",
            InstrumentVisualState.Stale => $"{Label}: {value}, stale, {FormatAge(age.GetValueOrDefault())} old",
            InstrumentVisualState.Undecoded => $"{Label}: raw bytes {DisplayValue}, undecoded",
            _ => $"{Label}: no value, {State.ToString().ToLowerInvariant()}",
        };
    }
}
