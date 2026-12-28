using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Adapters.Wire.Enhanced;

/// <summary>
/// Reads from modules that standard OBD does not reach, through an ELM327-type adapter over Bluetooth LE or USB (gate
/// G4). It asks only what the guard allows and an applicable definition permits. No screen or command uses it yet.
/// The permission is held by the transport: only a link opened for gate G4 lets a module be addressed.
/// </summary>
public sealed class ElmEnhancedReadExecutor : IAsyncDisposable
{
    private const string Source = "elm-enhanced";
    private const int MaxAsksWhilePending = 3;

    private readonly ElmEnhancedLink _link;
    private readonly ImmutableArray<VehicleSignalDefinition> _askable;
    private readonly int _maxDtcs;
    private readonly EnhancedEcuQuarantine _quarantine = new();
    private int _busy;

    private ElmEnhancedReadExecutor(ElmEnhancedLink link, ImmutableArray<VehicleSignalDefinition> askable, int maxDtcs)
    {
        _link = link;
        _askable = askable;
        _maxDtcs = maxDtcs;
    }

    /// <summary>Sets the adapter up. It takes the transport over and disposes it, also when this fails.</summary>
    /// <param name="duration">How long the link may be used.</param>
    /// <exception cref="InvalidOperationException">The definition does not allow any read of this car. Nothing was sent.</exception>
    /// <exception cref="IOException">The adapter could not be set up.</exception>
    public static async Task<ElmEnhancedReadExecutor> StartAsync(
        IElmTextTransport transport,
        VehicleDefinitionValidationResult definition,
        TimeSpan duration,
        ElmEnhancedReadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ElmEnhancedReadExecutor? started = null;
        try
        {
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
            options ??= new ElmEnhancedReadOptions();
            ImmutableArray<VehicleSignalDefinition> askable =
                definition is { IsValid: true, Pack: { } pack } && VehicleDefinitionEvaluator.AllowsDecoding(definition.ApplicabilityStatus)
                    ? [.. pack.Signals.Where(static s => s.Target is not null && EnhancedReadGuard.MayBeAsked(s))]
                    : [];
            if (askable.IsEmpty)
            {
                throw new InvalidOperationException("No vehicle definition allows a read of another module on this car.");
            }

            var gate = new ElmEnhancedCommandGate(options.Clock, options.Clock() + duration);
            var link = new ElmEnhancedLink(transport, gate, options);
            await link.StartAsync(cancellationToken).ConfigureAwait(false);
            started = new ElmEnhancedReadExecutor(link, askable, options.MaxDtcsPerModule);
            return started;
        }
        finally
        {
            if (started is null)
            {
                await transport.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>One read by identifier (0x22) or local identifier (0x21) that the definition names for this module.</summary>
    /// <exception cref="InvalidOperationException">This request is not allowed. Nothing was sent.</exception>
    /// <exception cref="IOException">The link was lost or cannot be trusted. It is closed and is not opened again.</exception>
    public async Task<EnhancedReadOutcome> ReadSignalAsync(
        EnhancedTarget target, ImmutableArray<byte> request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (EnhancedReadGuard.Refusal(target, request.AsSpan()) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        int identifier = request.AsSpan() switch
        {
            [0x21, var local] => local,
            [0x22, var high, var low] => (high << 8) | low,
            _ => -1,
        };
        if (!_askable.Any(s => s.Target == target && s.ServiceId == request[0] && s.DataIdentifier == identifier))
        {
            throw new InvalidOperationException("The vehicle definition does not name this read for this module.");
        }

        return await OneAtATimeAsync(() => AskAsync(target, request, cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>
    /// The module's fault codes (19 02 FF) and, when asked, the saved values (19 04) and extended data (19 06) of the
    /// first codes. Behind the gateway only a module that the definition names is asked.
    /// </summary>
    /// <returns>The code list first, then each record. Codes over the limit appear once, as not asked.</returns>
    /// <exception cref="InvalidOperationException">This module may not be asked. Nothing was sent.</exception>
    /// <exception cref="IOException">The link was lost or cannot be trusted. It is closed and is not opened again.</exception>
    public async Task<ImmutableArray<EnhancedReadOutcome>> ReadModuleDtcsAsync(
        EnhancedTarget target, bool includeSnapshotsAndExtended, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (EnhancedReadGuard.AddressProblem(target) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        // Which bytes behind the gateway must never be asked is not listed yet, so none is guessed.
        if (target.ExtendedAddress is not null && !_askable.Any(s => s.Target == target))
        {
            throw new InvalidOperationException("The vehicle definition does not name this module behind the gateway.");
        }

        return await OneAtATimeAsync(async () =>
        {
            EnhancedReadOutcome list = await AskAsync(target, [0x19, 0x02, 0xFF], cancellationToken).ConfigureAwait(false);
            var outcomes = ImmutableArray.CreateBuilder<EnhancedReadOutcome>();
            outcomes.Add(list);
            if (includeSnapshotsAndExtended)
            {
                ImmutableArray<ImmutableArray<byte>> codes = Codes(list);
                foreach (ImmutableArray<byte> code in codes.Take(_maxDtcs))
                {
                    outcomes.Add(await AskAsync(target, Record(0x04, code), cancellationToken).ConfigureAwait(false));
                    outcomes.Add(await AskAsync(target, Record(0x06, code), cancellationToken).ConfigureAwait(false));
                }

                if (codes.Length > _maxDtcs)
                {
                    outcomes.Add(NotAsked(target, Record(0x04, codes[_maxDtcs])));
                    outcomes.Add(NotAsked(target, Record(0x06, codes[_maxDtcs])));
                }
            }

            return outcomes.ToImmutable();
        }).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => _link.CloseAsync();

    private static ImmutableArray<byte> Record(byte subFunction, ImmutableArray<byte> code) =>
        [0x19, subFunction, .. code, 0xFF];

    /// <summary>The three bytes of each code in a "59 02" reply. A reply that does not divide evenly names none.</summary>
    private static ImmutableArray<ImmutableArray<byte>> Codes(EnhancedReadOutcome list)
    {
        ImmutableArray<byte> reply = list.Record.ApplicationPayload;
        return list.Status == EnhancedReadStatus.Answered && reply.Length >= 3 && (reply.Length - 3) % 4 == 0
            ? [.. Enumerable.Range(0, (reply.Length - 3) / 4).Select(i => reply.Slice(3 + (i * 4), 3))]
            : [];
    }

    private async Task<T> OneAtATimeAsync<T>(Func<Task<T>> read)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0)
        {
            throw new InvalidOperationException("Only one read may run at a time on one adapter.");
        }

        try
        {
            return await read().ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private async Task<EnhancedReadOutcome> AskAsync(
        EnhancedTarget target, ImmutableArray<byte> request, CancellationToken cancellationToken)
    {
        if (_link.IsClosed)
        {
            throw new IOException("The connection for reading other modules is closed.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!_quarantine.Allows(target.Module, request.AsSpan()))
        {
            return NotAsked(target, request);
        }

        ElmEnhancedReply reply;
        bool completed = false;
        try
        {
            await _link.SelectAsync(target, cancellationToken).ConfigureAwait(false);
            int asks = 0;
            do
            {
                string said = await _link.ExchangeAsync(Convert.ToHexString(request.AsSpan()), cancellationToken).ConfigureAwait(false);
                reply = ElmEnhancedReplyReader.Read(target, request.AsSpan(), said);
            }
            while (reply.Kind == ElmEnhancedReplyKind.Pending && ++asks < MaxAsksWhilePending);
            completed = true;
        }
        finally
        {
            // Cut off part way, the adapter may still owe a reply or point elsewhere.
            if (!completed)
            {
                await _link.CloseAsync().ConfigureAwait(false);
            }
        }

        if (reply.Kind != ElmEnhancedReplyKind.Answer)
        {
            _quarantine.TimedOut(target.Module);
            return Outcome(
                EnhancedReadStatus.NoAnswer,
                reply.Kind == ElmEnhancedReplyKind.Pending ? ObdRawPayloadKind.QueryTimeout : ObdRawPayloadKind.QueryNoResponse,
                target, request, [],
                reply.Kind == ElmEnhancedReplyKind.Unreadable ? Source + ":unreadable-reply" : Source);
        }

        _quarantine.Answered(target.Module);
        bool refused = reply.Payload is [0x7F, _, _];
        if (refused)
        {
            _quarantine.Refused(target.Module, request.AsSpan(), reply.Payload[2]);
        }

        return Outcome(
            refused ? EnhancedReadStatus.Refused : EnhancedReadStatus.Answered,
            ObdRawPayloadKind.CompleteApplicationPayload, target, request, reply.Payload, Source);
    }

    private static EnhancedReadOutcome NotAsked(EnhancedTarget target, ImmutableArray<byte> request) =>
        Outcome(EnhancedReadStatus.NotAsked, ObdRawPayloadKind.QueryNotAttempted, target, request, [], Source);

    private static EnhancedReadOutcome Outcome(
        EnhancedReadStatus status, ObdRawPayloadKind kind, EnhancedTarget target, ImmutableArray<byte> request,
        ImmutableArray<byte> reply, string context) =>
        new(status, new EnhancedDiagnosticRawEnvelopeV1(
            kind,
            ProvenanceVerification.Unverified,
            target.Module,
            request[0],
            request[0] == 0x19 ? request[1] : null,
            request.AsSpan() switch
            {
                [0x21, var local] => local,
                [0x22, var high, var low] => (ushort)((high << 8) | low),
                _ => null,
            },
            context,
            reply));
}
