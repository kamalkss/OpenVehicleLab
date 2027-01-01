using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Enhanced;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Adapters.Wire.Enhanced;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Reads from modules that standard OBD does not reach, through a J2534 interface, under its own permission (gate G4).
/// It asks only what the guard allows and either an applicable definition names or, for fault codes only, the list of
/// the chosen make group holds (ADR 0007).
/// </summary>
public sealed class EnhancedReadExecutor : IDisposable
{
    private const uint Loopback = 0x01;
    private const uint StartOfMessage = 0x02;
    private const uint TransmitDone = 0x08;
    private const int WriteTimeoutMs = 500;
    private const int ReplyMs = 1000;
    private const int MaxWaits = 8;
    private const int MaxReads = 64;

    private readonly J2534Connection _connection;
    private readonly uint _baud;
    private readonly ImmutableArray<VehicleSignalDefinition> _askable;
    private readonly ImmutableArray<EnhancedTarget> _listed;
    private readonly Func<DateTimeOffset> _clock;
    private readonly DateTimeOffset _deadline;
    private readonly EnhancedEcuQuarantine _quarantine = new();
    private uint? _channel;
    private EnhancedTarget? _target;
    private bool _closed;
    private DualAnchorTrialPlan? _trial;

    private EnhancedReadExecutor(
        J2534Connection connection, ImmutableArray<VehicleSignalDefinition> askable, ImmutableArray<EnhancedTarget> listed,
        Func<DateTimeOffset> clock, DateTimeOffset deadline, uint baud)
    {
        _listed = listed;
        _baud = baud;
        _connection = connection;
        _askable = askable;
        _clock = clock;
        _deadline = deadline;
    }

    /// <exception cref="InvalidOperationException">The definition does not allow any read of this car.</exception>
    /// <exception cref="OpenRefusedException">There is no permission for gate G4.</exception>
    public static EnhancedReadExecutor Open(
        J2534HostConfig config, J2534Endpoint endpoint, VehicleDefinitionValidationResult definition, TimeSpan duration,
        EnhancedReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        ImmutableArray<VehicleSignalDefinition> askable =
            definition is { IsValid: true, Pack: { } pack } && VehicleDefinitionEvaluator.AllowsDecoding(definition.ApplicabilityStatus)
                ? [.. pack.Signals.Where(static s => s.Target is not null && EnhancedReadGuard.MayBeAsked(s))]
                : [];
        if (askable.IsEmpty)
        {
            throw new InvalidOperationException("No vehicle definition allows a read of another module on this car.");
        }

        return Connect(config, endpoint, askable, [], duration, options);
    }

    /// <summary>For a fault scan without a vehicle definition, as the ELM executor has it.</summary>
    /// <exception cref="OpenRefusedException">There is no permission for gate G4.</exception>
    public static EnhancedReadExecutor OpenForListedFaults(
        J2534HostConfig config, J2534Endpoint endpoint, CarBrandFamily family, TimeSpan duration, EnhancedReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        return Connect(config, endpoint, [], [.. BrandSafeModuleCatalog.For(family).Select(static m => m.Target)], duration, options);
    }

    /// <summary>For one dual-anchor trial, as the ELM executor has it.</summary>
    /// <exception cref="InvalidOperationException">This signal may not be tried. Nothing was opened.</exception>
    /// <exception cref="OpenRefusedException">There is no permission for gate G4.</exception>
    public static EnhancedReadExecutor OpenForTrial(
        J2534HostConfig config, J2534Endpoint endpoint, VehicleDefinitionValidationResult definition, string signalId,
        TimeSpan duration, EnhancedReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        DualAnchorTrialPlan trial = DualAnchorTrialPlan.Create(definition, signalId, config.Clock);
        EnhancedReadExecutor executor = Connect(config, endpoint, [], [], duration, options);
        executor._trial = trial;
        return executor;
    }

    /// <summary>The candidate, then one standard value of the same module (mode 01).</summary>
    /// <exception cref="InvalidOperationException">No trial, a value that is not an anchor, or the limit is reached. Nothing was sent.</exception>
    public ImmutableArray<EnhancedReadOutcome> ReadCandidatePair(byte anchorItem)
    {
        DualAnchorTrialPlan trial = _trial ?? throw new InvalidOperationException("This link was not opened for a trial.");
        EnsureOpen();
        ImmutableArray<byte> anchor = trial.NextPair(anchorItem);
        return [Ask(trial.Target, trial.Request), Ask(trial.Target, anchor)];
    }

    private static EnhancedReadExecutor Connect(
        J2534HostConfig config, J2534Endpoint endpoint, ImmutableArray<VehicleSignalDefinition> askable,
        ImmutableArray<EnhancedTarget> listed, TimeSpan duration, EnhancedReadOptions? options)
    {
        DateTimeOffset deadline = config.Clock() + duration;
        J2534OpenResult result = J2534AcquisitionHost.TryOpen(config, OpenScope.G4EnhancedRead, endpoint, duration);
        return result.Connection is { } connection
            ? new EnhancedReadExecutor(connection, askable, listed, config.Clock, deadline, (options ?? new EnhancedReadOptions()).EnhancedCanBaud)
            : throw new OpenRefusedException(result.Decision.Reason, $"Not opened ({OpenScope.G4EnhancedRead}): {result.Decision.Message}");
    }

    /// <exception cref="InvalidOperationException">This request is not allowed. Nothing was sent.</exception>
    /// <exception cref="IOException">The interface was lost. It is closed and is not opened again.</exception>
    public EnhancedReadOutcome Read(EnhancedTarget target, ImmutableArray<byte> request)
    {
        ArgumentNullException.ThrowIfNull(target);
        EnsureOpen();
        Require(target, request.AsSpan());
        return Ask(target, request);
    }

    private void EnsureOpen()
    {
        if (_closed)
        {
            throw new IOException("The connection for reading other modules is closed.");
        }

        if (_clock() >= _deadline)
        {
            throw new IOException("The permitted connection time has ended.");
        }
    }

    private EnhancedReadOutcome Ask(EnhancedTarget target, ImmutableArray<byte> request)
    {
        ReadOnlySpan<byte> bytes = request.AsSpan();
        if (!_quarantine.Allows(target.Module, bytes))
        {
            return Outcome(EnhancedReadStatus.NotAsked, ObdRawPayloadKind.QueryNotAttempted, target, request, []);
        }

        try
        {
            ImmutableArray<byte>? reply = Exchange(target, request);
            if (reply is not { } answer)
            {
                if (!EnhancedReadGuard.IsStandardRead(target, bytes))
                {
                    _quarantine.TimedOut(target.Module);
                }

                return Outcome(EnhancedReadStatus.NoAnswer, ObdRawPayloadKind.QueryTimeout, target, request, []);
            }

            _quarantine.Answered(target.Module);
            bool refused = answer is [0x7F, _, _];
            if (refused)
            {
                _quarantine.Refused(target.Module, bytes, answer[2]);
            }

            return Outcome(
                refused ? EnhancedReadStatus.Refused : EnhancedReadStatus.Answered,
                ObdRawPayloadKind.CompleteApplicationPayload, target, request, answer);
        }
        catch (J2534Exception ex) when (ex.Code != J2534Exception.DeviceNotConnected)
        {
            _quarantine.TimedOut(target.Module);
            return Outcome(EnhancedReadStatus.NoAnswer, ObdRawPayloadKind.QueryTimeout, target, request, []);
        }
        catch (J2534Exception ex)
        {
            Dispose();
            throw new IOException($"The J2534 interface stopped answering (error {ex.Code}), so the connection was closed.", ex);
        }
    }

    /// <summary>The module's fault codes and, when asked, the saved values and extended data of the first codes.</summary>
    /// <exception cref="InvalidOperationException">This module may not be asked. Nothing was sent.</exception>
    /// <exception cref="IOException">The interface was lost. It is closed and is not opened again.</exception>
    public ImmutableArray<EnhancedReadOutcome> ReadModuleDtcs(EnhancedTarget target, bool includeSnapshotsAndExtended, int maxDtcs)
    {
        EnhancedReadOutcome list = Read(target, [0x19, 0x02, 0xFF]);
        var outcomes = ImmutableArray.CreateBuilder<EnhancedReadOutcome>();
        outcomes.Add(list);
        if (ElmEnhancedReadExecutor.LacksService19(list))
        {
            outcomes.Add(Read(target, ElmEnhancedReadExecutor.KwpCodesByStatus));
        }

        if (includeSnapshotsAndExtended)
        {
            foreach (ImmutableArray<byte> code in ElmEnhancedReadExecutor.Codes(list).Take(maxDtcs))
            {
                outcomes.Add(Read(target, [0x19, 0x04, .. code, 0xFF]));
                outcomes.Add(Read(target, [0x19, 0x06, .. code, 0xFF]));
            }
        }

        return outcomes.ToImmutable();
    }

    public void Dispose()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        try
        {
            Disconnect();
        }
        catch (IOException)
        {
            // Closing the interface below also ends the channel.
        }
        finally
        {
            _connection.Dispose();
        }
    }

    /// <summary>The voltage the interface measures, or null when it gives none. Nothing is asked of the car.</summary>
    public double? ReadBatteryVoltage()
    {
        try
        {
            return _connection.Library.ReadBatteryVoltageMillivolts(_connection.DeviceId) is int millivolts and > 0 and < 100_000
                ? millivolts / 1000.0
                : null;
        }
        catch (J2534Exception)
        {
            return null;
        }
    }

    private void Require(EnhancedTarget target, ReadOnlySpan<byte> request)
    {
        if (EnhancedReadGuard.IsStandardRead(target, request))
        {
            if (!_listed.Contains(target) && !_askable.Any(s => s.Target == target) && _trial?.Target != target)
            {
                throw new InvalidOperationException("This standard read may not be sent to this module.");
            }

            return;
        }

        if (EnhancedReadGuard.Refusal(target, request) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        byte service = request[0];
        if (_askable.IsEmpty)
        {
            if (service is not (0x18 or 0x19) || !_listed.Contains(target))
            {
                throw new InvalidOperationException("Only the fault codes of a listed module may be read without a vehicle definition.");
            }

            return;
        }

        int identifier = request is [0x21, var local] ? local : request is [0x22, var high, var low] ? (high << 8) | low : -1;
        if (!_askable.Any(s => s.Target == target && (service is 0x18 or 0x19 || (s.ServiceId == service && s.DataIdentifier == identifier))))
        {
            throw new InvalidOperationException("The vehicle definition does not name this read for this module.");
        }
    }

    private ImmutableArray<byte>? Exchange(EnhancedTarget target, ImmutableArray<byte> request)
    {
        uint channel = Select(target);
        bool wide = target.TxCanId.Length == 8;
        uint flags = J2534Protocol.FramePad
            | (wide ? J2534Protocol.Can29BitId : 0)
            | (target.ExtendedAddress is null ? 0 : J2534Protocol.ExtendedAddress);
        J2534Message message = Message(target.TxCanId, target.ExtendedAddress, request.AsSpan(), flags);

        // The last check, on the bytes themselves.
        int header = target.ExtendedAddress is null ? 4 : 5;
        Require(target, message.Data.AsSpan()[header..]);

        _connection.Library.ClearBuffers(channel);
        _connection.Library.WriteMessage(channel, message, WriteTimeoutMs);

        J2534Message expected = Message(target.RxCanId, target.ExtendedAddress, [], flags);
        byte service = request[0];
        int waits = 0;
        for (int read = 0; read < MaxReads; read++)
        {
            IReadOnlyList<J2534Message> messages = _connection.Library.ReadMessages(channel, 1, ReplyMs);
            if (messages.Count == 0)
            {
                if (waits is 0 or > MaxWaits)
                {
                    return null;
                }

                waits++;
                continue;
            }

            J2534Message received = messages[0];
            ReadOnlySpan<byte> data = received.Data.AsSpan();
            if ((received.RxStatus & (Loopback | TransmitDone)) != 0 || data.Length < header
                || !data[..header].SequenceEqual(expected.Data.AsSpan()))
            {
                continue;
            }

            ReadOnlySpan<byte> reply = data[header..];
            if ((received.RxStatus & StartOfMessage) != 0 || (reply is [0x7F, var asked, 0x78] && asked == service))
            {
                if (++waits > MaxWaits)
                {
                    return null;
                }
            }
            else if (reply.Length is > 0 and <= EnhancedDiagnosticRawEnvelopeV1.MaxApplicationPayloadBytes
                && (reply[0] == service + 0x40 || (reply is [0x7F, var refused, _] && refused == service)))
            {
                return [.. reply];
            }
        }

        return null;
    }

    /// <summary>One channel with one filter, for the module being asked. Nothing is sent to the car by this.</summary>
    private uint Select(EnhancedTarget target)
    {
        if (_channel is { } open && _target == target)
        {
            return open;
        }

        Disconnect();
        bool wide = target.TxCanId.Length == 8;
        uint channel = _connection.Library.Connect(
            _connection.DeviceId, J2534Protocol.Iso15765, wide ? J2534Protocol.Can29BitId : 0, _baud);
        _channel = channel;
        uint flags = J2534Protocol.FramePad
            | (wide ? J2534Protocol.Can29BitId : 0)
            | (target.ExtendedAddress is null ? 0 : J2534Protocol.ExtendedAddress);
        var mask = new J2534Message(
            J2534Protocol.Iso15765, flags,
            ImmutableArray.Create(Enumerable.Repeat((byte)0xFF, target.ExtendedAddress is null ? 4 : 5).ToArray()));
        _connection.Library.StartFlowControlFilter(
            channel, mask, Message(target.RxCanId, target.ExtendedAddress, [], flags), Message(target.TxCanId, target.ExtendedAddress, [], flags));
        _target = target;
        return channel;
    }

    private void Disconnect()
    {
        _target = null;
        if (_channel is { } channel)
        {
            _channel = null;
            _connection.Library.Disconnect(channel);
        }
    }

    private static J2534Message Message(string canId, byte? extended, ReadOnlySpan<byte> payload, uint flags)
    {
        int header = extended is null ? 4 : 5;
        var data = new byte[header + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(data, Convert.ToUInt32(canId, 16));
        if (extended is { } address)
        {
            data[4] = address;
        }

        payload.CopyTo(data.AsSpan(header));
        return new J2534Message(J2534Protocol.Iso15765, flags, ImmutableArray.Create(data));
    }

    private static EnhancedReadOutcome Outcome(
        EnhancedReadStatus status, ObdRawPayloadKind kind, EnhancedTarget target, ImmutableArray<byte> request,
        ImmutableArray<byte> reply) =>
        new(status, new EnhancedDiagnosticRawEnvelopeV1(
            kind,
            ProvenanceVerification.Unverified,
            target.Module,
            request[0],
            request[0] == 0x19 ? request[1] : null,
            request is [0x21, var local] ? local : request is [0x22, var high, var low] ? (ushort)((high << 8) | low) : null,
            "j2534",
            reply));
}
