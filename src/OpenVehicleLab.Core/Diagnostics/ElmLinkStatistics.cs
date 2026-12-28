using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>How one question to an adapter ended.</summary>
public enum ElmReplyKind
{
    Answered,

    /// <summary>The adapter said that no module answered.</summary>
    NoData,

    /// <summary>Every module that answered refused the question.</summary>
    Refused,
    Damaged,

    /// <summary>The adapter reported a problem with the car's network, with its power, or with itself.</summary>
    Problem,

    /// <summary>The adapter does not know the command.</summary>
    NotUnderstood,

    /// <summary>Nothing complete came back in time.</summary>
    NoReply,

    /// <summary>The link was closed so soon after the question that a reply could not be expected yet.</summary>
    Unfinished,
}

/// <summary>How many questions ended in one way.</summary>
public sealed record ElmReplyCount(ElmReplyKind Kind, int Count);

/// <summary>How long one adapter command took.</summary>
public sealed record ElmCommandTime(string Command, double Milliseconds);

/// <summary>What was measured for one kind of question.</summary>
/// <param name="TypicalMs">The middle reply time. Null when nothing came back.</param>
public sealed record ElmReplyGroup(int Asked, ImmutableArray<ElmReplyCount> Kinds, double? TypicalMs, double? SlowestMs)
{
    public static ElmReplyGroup Empty { get; } = new(0, [], null, null);

    public int Count(ElmReplyKind kind) => Kinds.FirstOrDefault(k => k.Kind == kind)?.Count ?? 0;
}

/// <summary>What <see cref="ElmLinkMeter"/> measured on one link. It holds no reply text.</summary>
/// <param name="Adapter">Questions the adapter answers by itself.</param>
/// <param name="Car">Questions the adapter passed on to the car.</param>
/// <param name="CarAnswersPerSecond">Null with fewer than two answers.</param>
public sealed record ElmLinkStatistics(
    ElmReplyGroup Adapter,
    ElmReplyGroup Car,
    ImmutableArray<ElmCommandTime> AdapterCommands,
    double? CarAnswersPerSecond,
    bool LinkLost);
