using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.CheckUp;

/// <summary>The blocks of a check-up, in the order they are shown.</summary>
public enum CheckUpTopic
{
    SystemHealth,
    Faults,
    WarningLight,
    FreezeFrame,
    SelfTests,
    Battery,
    Findings,
    LimitsApplied,
    Bookmarks,
    Baseline,
    GuidedTest,
    NotChecked,
}

/// <summary>There is no tone for "good": the app never says that a car is fine.</summary>
public enum CheckUpTone
{
    Plain,
    Attention,
    NotChecked,
}

/// <summary>Where the technical details of an item are.</summary>
public enum CheckUpPlace
{
    None,
    Fault,
    Sensor,
    Findings,
}

/// <summary>What one recording says about a car, in plain words, and what it does not say.</summary>
/// <param name="Source">Whether this is a real car, invented values or an imported file.</param>
/// <param name="Cautions">Reasons to trust the whole page less. Shown first.</param>
public sealed record CheckUpPage(string Source, ImmutableArray<string> Cautions, ImmutableArray<CheckUpSection> Sections);

/// <param name="Summary">Never empty when there are no items: an empty block says why it is empty.</param>
public sealed record CheckUpSection(CheckUpTopic Topic, string Title, string Summary, ImmutableArray<CheckUpItem> Items)
{
    /// <summary>What the second and third column of the rows hold, if they need a heading.</summary>
    public string? ValueHeading { get; init; }

    public string? ComparedHeading { get; init; }
}

public sealed record CheckUpItem(string Title, string Text, CheckUpTone Tone = CheckUpTone.Plain)
{
    public string? State { get; init; }

    public string? Module { get; init; }

    public string? Warning { get; init; }

    public ImmutableArray<CheckUpRow> Rows { get; init; } = [];

    public ImmutableArray<string> LookAtNext { get; init; } = [];

    public ImmutableArray<string> OtherExplanations { get; init; } = [];

    public CheckUpPlace Place { get; init; }

    /// <summary>The fault code, sensor or rule to select there.</summary>
    public string? Subject { get; init; }
}

public sealed record CheckUpRow(string Name, string Value, string? Compared = null);
