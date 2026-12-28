using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// ADR 0003 Option A exchange timing for ELM/STN request-response pairs (ELM-only; passive CAN dequeue has
/// different semantics). Nominal sample time is reply-complete <c>t4</c> with uncertainty half-width
/// <c>(t4 - t2) / 2</c>, where <c>t2</c> is write-complete.
/// </summary>
public readonly record struct ElmExchangeTiming
{
    public ElmExchangeTiming(TimeSpan writeCompleteElapsed, TimeSpan replyCompleteElapsed)
    {
        if (replyCompleteElapsed < writeCompleteElapsed)
        {
            throw new ArgumentOutOfRangeException(
                nameof(replyCompleteElapsed),
                replyCompleteElapsed,
                $"Reply-complete instant t4 ({replyCompleteElapsed}) cannot be earlier than write-complete instant t2 ({writeCompleteElapsed}).");
        }

        WriteCompleteElapsed = writeCompleteElapsed;
        ReplyCompleteElapsed = replyCompleteElapsed;
    }

    /// <summary>Clock-elapsed instant when the command finished writing (t2).</summary>
    public TimeSpan WriteCompleteElapsed { get; }

    /// <summary>Clock-elapsed instant when the reply prompt was read (t4).</summary>
    public TimeSpan ReplyCompleteElapsed { get; }

    /// <summary>Nominal sample time on the session clock: t4 (ADR 0003 Option A).</summary>
    public TimeSpan NominalElapsed => ReplyCompleteElapsed;

    /// <summary>Uncertainty half-width around the nominal time: (t4 - t2) / 2 (ADR 0003 Option A).</summary>
    public TimeSpan HalfWidth => (ReplyCompleteElapsed - WriteCompleteElapsed) / 2;
}

/// <summary>
/// Immutable per-responder projection of an ELM/STN exchange carrying responder identity (named or
/// <see cref="ResponderId.Unknown"/>), operation, ADR 0003 timing, quality, raw context, and an optional
/// committed SQLite reference (<c>null</c> when unpersisted — never fabricated).
/// </summary>
public sealed record ElmExchangeContext(
    ResponderId Responder,
    string ResponderKey,
    ElmApprovedOperation Operation,
    ElmExchangeTiming Timing,
    ElmResponseStatus Quality,
    string RawContext,
    string? TransportContext,
    ImmutableArray<byte> ApplicationPayload,
    bool IsIsoTpReassembled,
    DiagnosticEvidenceReference? CommittedReference = null)
{
    public bool IsCleanOk => Quality == ElmResponseStatus.Ok;

    public bool IsPartialWithAdapterError => Quality == ElmResponseStatus.PartialWithAdapterError;

    public ElmExchangeContext WithCommittedReference(DiagnosticEvidenceReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!reference.IsPersisted)
        {
            throw new ArgumentException(
                "CommittedReference must refer to a persisted record with SessionId and AppendIndex.",
                nameof(reference));
        }

        return this with { CommittedReference = reference };
    }
}

/// <summary>
/// Immutable ELM/STN exchange result preserving ADR 0003 timing, responder projections (never merging anonymous
/// headerless lines), adapter quality status, raw transcript context, and optional committed reference.
/// </summary>
public sealed record ElmExchangeResult(
    ElmApprovedOperation Operation,
    DateTimeOffset ObservedUtc,
    ElmExchangeTiming Timing,
    ElmResponseStatus Status,
    string RawTranscript,
    string? TransportContext,
    string? ErrorDetail,
    ImmutableArray<ElmExchangeContext> Responders,
    DiagnosticEvidenceReference? CommittedReference = null)
{
    public bool IsCleanOk => Status == ElmResponseStatus.Ok;

    public bool IsPartialWithAdapterError => Status == ElmResponseStatus.PartialWithAdapterError;

    public ElmExchangeResult WithCommittedReference(DiagnosticEvidenceReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (!reference.IsPersisted)
        {
            throw new ArgumentException(
                "CommittedReference must refer to a persisted record with SessionId and AppendIndex.",
                nameof(reference));
        }

        return this with { CommittedReference = reference };
    }

    internal static ElmExchangeResult FromParseResult(
        ElmApprovedOperation operation,
        DateTimeOffset observedUtc,
        ElmExchangeTiming timing,
        ElmResponseParseResult parseResult,
        string protocolDescription)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(parseResult);

        string exchangeTransportContext = parseResult.Status switch
        {
            ElmResponseStatus.PartialWithAdapterError => $"elm-adapter-partial:{protocolDescription}",
            ElmResponseStatus.Ok => $"elm-adapter:{protocolDescription}",
            _ => $"elm-adapter:{parseResult.Status}",
        };

        var responderContexts = ImmutableArray.CreateBuilder<ElmExchangeContext>(parseResult.Responders.Length);
        int anonOrdinal = 0;

        foreach (ElmParsedResponderPayload resp in parseResult.Responders)
        {
            var responder = new ResponderId(resp.SourceEcu);
            string responderKey = responder.IsUnknown
                ? $"__anon_{anonOrdinal++.ToString("D4", CultureInfo.InvariantCulture)}"
                : responder.Value;

            string respTransportContext = parseResult.Status == ElmResponseStatus.PartialWithAdapterError
                ? $"elm-adapter-partial:{protocolDescription}"
                : resp.IsIsoTpReassembled
                    ? $"elm-isotp-reassembled:{protocolDescription}"
                    : $"elm-adapter:{protocolDescription}";

            responderContexts.Add(new ElmExchangeContext(
                responder,
                responderKey,
                operation,
                timing,
                parseResult.Status,
                resp.RawLines,
                respTransportContext,
                resp.ApplicationPayload,
                resp.IsIsoTpReassembled,
                CommittedReference: null));
        }

        return new ElmExchangeResult(
            operation,
            observedUtc,
            timing,
            parseResult.Status,
            parseResult.RawTranscript,
            exchangeTransportContext,
            parseResult.ErrorDetail,
            responderContexts.ToImmutable(),
            CommittedReference: null);
    }
}
