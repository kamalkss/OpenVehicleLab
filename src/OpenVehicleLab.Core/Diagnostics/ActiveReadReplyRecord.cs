namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. Every received reply is kept, attached or not, with its raw bytes, responder, arrival time and
/// reason. <see cref="ExchangeSequence"/> is set only when the reply completed that exchange.
/// </summary>
internal sealed record ActiveReadReplyRecord(
    long ArrivalOrder,
    ResponderId From,
    string RawHex,
    TimeSpan ArrivedElapsed,
    ActiveReadReplyDisposition Disposition,
    long? ExchangeSequence,
    string Reason);
