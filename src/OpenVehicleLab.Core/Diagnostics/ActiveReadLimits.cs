namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. Fixed capacities and the pending-reply bound of one <see cref="SingleRequestDiagnosticReader"/>.
/// Nothing in the model grows without a limit. Reaching a limit is never silent: new requests are refused with
/// <see cref="ActiveReadRefusalReason.CapacityExhausted"/>, replies that cannot be kept are counted as dropped, and the
/// reader reports <see cref="SingleRequestDiagnosticReader.IsComplete"/> as false.
/// </summary>
internal sealed record ActiveReadLimits
{
    /// <summary>Exchanges kept. Once reached, new requests are refused.</summary>
    public int MaxExchanges { get; init; } = 1024;

    /// <summary>Replies kept in the log. Once reached, new requests are refused and further replies are counted as dropped.</summary>
    public int MaxReplies { get; init; } = 4096;

    /// <summary>Refusals kept in the log. Further refusals are still returned to the caller but counted as dropped.</summary>
    public int MaxRefusals { get; init; } = 1024;

    /// <summary>Distinct named responders tracked inside one response window. Further responders are counted as dropped.</summary>
    public int MaxRespondersPerWindow { get; init; } = 64;

    /// <summary>Payload bytes kept as hex per logged reply. Longer payloads are cut and say how many bytes were left out.</summary>
    public int MaxLoggedReplyBytes { get; init; } = 64;

    /// <summary>
    /// Longest time from the start of a request that response-pending replies (NRC 0x78) may keep it open. It is never
    /// shorter than the request's own deadline. When it is reached the exchange times out.
    /// </summary>
    public TimeSpan MaxExtendedDeadline { get; init; } = TimeSpan.FromSeconds(5);

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxExchanges, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxReplies, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxRefusals, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxRespondersPerWindow, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxLoggedReplyBytes, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxExtendedDeadline, TimeSpan.Zero);
    }
}
