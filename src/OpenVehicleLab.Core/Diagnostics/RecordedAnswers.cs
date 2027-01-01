using OpenVehicleLab.Core.Assembly;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>For each standard item asked in a recording, what came back. It lets "nothing found" differ from "not read".</summary>
public sealed class RecordedAnswers
{
    private readonly Dictionary<(byte Service, byte? Parameter), ReadAnswer> _answers = [];

    /// <summary>The value of service 01 item 1C that names a car built to the European rules (EOBD) only.</summary>
    private const byte Eobd = 0x06;
    private const byte PermanentCodes = 0x0A;

    private bool _isEobd;
    private bool _permanentTimedOut;

    /// <summary>
    /// The European rules do not ask for permanent codes, so an EOBD car that has none to give does not support them.
    /// A timeout or a damaged reply says nothing about that.
    /// </summary>
    internal bool IsNotSupportedByEobd(byte service) =>
        service == PermanentCodes && _isEobd && !_permanentTimedOut
        && Of(service) is var answer && answer != ReadAnswer.NotAsked && (answer & ~(ReadAnswer.NoAnswer | ReadAnswer.NotOffered)) == 0;

    internal void Add(ObdRawEnvelopeV1 envelope, RecordKind kind)
    {
        _permanentTimedOut |= envelope is { RequestedService: PermanentCodes, PayloadKind: ObdRawPayloadKind.QueryTimeout };
        _isEobd |= envelope is { RequestedService: 0x01, RequestedParameter: 0x1C, ApplicationPayload: { IsDefault: false, Length: 3 } payload }
            && payload[0] == 0x41 && payload[1] == 0x1C && payload[2] == Eobd;

        if (envelope.RequestedService is not { } service)
        {
            return;
        }

        (byte, byte?) key = (service, envelope.RequestedParameter);
        _answers[key] = _answers.GetValueOrDefault(key) | Classify(envelope, service, kind);
    }

    public ReadAnswer Of(byte service, byte parameter) => _answers.GetValueOrDefault((service, parameter));

    /// <summary>Everything that came back for a service, whatever item was asked.</summary>
    public ReadAnswer Of(byte service) =>
        _answers.Where(a => a.Key.Service == service).Aggregate(ReadAnswer.NotAsked, static (all, a) => all | a.Value);

    /// <summary>For each kind of fault code asked about: true only when every answer was complete.</summary>
    internal IReadOnlyDictionary<byte, bool> FaultReads() => ShareSafeSummary.FaultReads
        .Select(kind => (kind.Service, Answer: Of(kind.Service)))
        .Where(static read => read.Answer != ReadAnswer.NotAsked)
        .ToDictionary(static read => read.Service, static read => read.Answer == ReadAnswer.Answered);

    private static ReadAnswer Classify(ObdRawEnvelopeV1 envelope, byte service, RecordKind kind)
    {
        if (envelope.PayloadKind == ObdRawPayloadKind.QueryNotAttempted)
        {
            return ReadAnswer.NotAsked;
        }

        // A reply that came with an adapter error is kept out of the analysis (ADR 0003), so it counts as damaged.
        if (envelope.TransportContext is { } context
            && (context == "elm-adapter:Malformed" || context.StartsWith("elm-adapter-partial:", StringComparison.Ordinal)))
        {
            return ReadAnswer.Damaged;
        }

        ReadOnlySpan<byte> payload = envelope.ApplicationPayload.IsDefault ? default : envelope.ApplicationPayload.AsSpan();
        bool isDiscovery = envelope.TransportContext?.StartsWith("elm-discovery:", StringComparison.Ordinal) == true;
        if (envelope.PayloadKind != ObdRawPayloadKind.CompleteApplicationPayload || payload.IsEmpty
            || (kind != RecordKind.RawBytes && !isDiscovery))
        {
            return ReadAnswer.NoAnswer;
        }

        if (payload[0] == 0x7F)
        {
            return payload.Length != 3 || payload[1] != service ? ReadAnswer.Damaged
                : payload[2] is 0x11 or 0x12 or 0x31 ? ReadAnswer.NotOffered
                : ReadAnswer.Refused;
        }

        return IsWhole(payload, service, envelope.RequestedParameter, envelope.SourceEcu) ? ReadAnswer.Answered : ReadAnswer.Damaged;
    }

    private static bool IsWhole(ReadOnlySpan<byte> payload, byte service, byte? parameter, string? sourceEcu)
    {
        if (payload[0] != (service | 0x40))
        {
            return false;
        }

        if (service is 0x03 or 0x07 or 0x0A)
        {
            return !ObdDtcParser.ParseObdResponse(payload, sourceEcu, service).IsMalformed;
        }

        if (parameter is not { } asked)
        {
            return true;
        }

        if (payload.Length < 2 || payload[1] != asked)
        {
            return false;
        }

        // Only live values have one known length here. The other services are judged by their own decoders.
        return service != 0x01 || !ObdPidCatalog.TryGet(asked, out ObdPidDefinition? item) || item is null
            || payload.Length - 2 == item.ExpectedByteLength || payload.Length - 2 == item.OtherByteLength;
    }
}
