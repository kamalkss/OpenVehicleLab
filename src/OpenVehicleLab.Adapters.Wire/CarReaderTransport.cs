using System.Text;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Text link to the car-reader board. Only <see cref="Open"/> creates one, so no port is ever opened without a
/// current local grant for the exact board, build and purpose.
/// </summary>
public sealed class CarReaderTransport : IElmTextTransport
{
    private readonly IClosedPolicyTransport _port;
    private readonly IEndpointLease _lease;
    // Which check runs is fixed by how the link was opened.
    private readonly Func<string, byte[]> _encode;
    private readonly byte[] _buffer = new byte[1024];
    private Task<int>? _pendingRead;
    private bool _disposed;

    private CarReaderTransport(IClosedPolicyTransport port, IEndpointLease lease, Func<string, byte[]> encode)
    {
        _port = port;
        _lease = lease;
        _encode = encode;
    }

    /// <param name="duration">How long the link may be used. The grant must cover all of it; writes stop when it ends.</param>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    public static CarReaderTransport Open(
        ClosedPolicyHostConfig config,
        CarReaderTarget target,
        ClosedPolicyEndpointDescriptor endpoint,
        TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        OpenScope scope = target switch
        {
            CarReaderTarget.Car => OpenScope.G3CarRead,
            CarReaderTarget.BenchPretendCar => OpenScope.BenchPretendCar,
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };

        DateTimeOffset deadline = config.Clock() + duration;
        ClosedPolicyOpenResult result = ClosedPolicyAcquisitionHost.TryOpenRevalidated(config, scope, endpoint, duration);
        if (!result.IsAllowed || result.Transport is null || result.Lease is null)
        {
            throw new OpenRefusedException(result.Decision.Reason, $"Not opened ({scope}): {result.Decision.Message}");
        }

        return new CarReaderTransport(
            result.Transport, result.Lease, new ApprovedCommandGate(genericAdapter: false, checkCommands: null, config.Clock, deadline).Encode);
    }

    /// <summary>
    /// Opens a paired Bluetooth adapter's COM port to check it. This link accepts only five fixed adapter commands,
    /// none of which makes the adapter talk to the car.
    /// </summary>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    public static CarReaderTransport OpenBluetoothAdapter(
        ClosedPolicyHostConfig config,
        ClosedPolicyEndpointDescriptor endpoint,
        TimeSpan duration) =>
        OpenAdapter(config, OpenScope.G3BluetoothAdapter, endpoint, duration, UsbObdAdapters.DefaultBaudRate, ApprovedCommandGate.BluetoothCheckCommands);

    /// <summary>
    /// Opens a paired Bluetooth adapter's COM port to read a parked car. The adapter's firmware is not ours: this
    /// link limits what the app asks, not what the adapter does by itself.
    /// </summary>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    public static CarReaderTransport OpenBluetoothRead(
        ClosedPolicyHostConfig config,
        ClosedPolicyEndpointDescriptor endpoint,
        TimeSpan duration) =>
        OpenAdapter(config, OpenScope.G3BluetoothRead, endpoint, duration, UsbObdAdapters.DefaultBaudRate, checkCommands: null);

    /// <summary>Opens a USB OBD-II adapter to check it. Only six fixed adapter commands are accepted; none reaches the car.</summary>
    /// <param name="baudRate">One of <see cref="UsbObdAdapters.BaudRates"/>.</param>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    public static CarReaderTransport OpenUsbObdAdapter(
        ClosedPolicyHostConfig config,
        ClosedPolicyEndpointDescriptor endpoint,
        TimeSpan duration,
        int baudRate = UsbObdAdapters.DefaultBaudRate) =>
        OpenAdapter(config, OpenScope.G3UsbObdAdapter, endpoint, duration, baudRate, ApprovedCommandGate.AdapterCheckCommands);

    /// <summary>Opens a USB OBD-II adapter to read a parked car, under the same limits as <see cref="OpenBluetoothRead"/>.</summary>
    /// <param name="baudRate">The speed at which the adapter answered its check.</param>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    public static CarReaderTransport OpenUsbObdRead(
        ClosedPolicyHostConfig config,
        ClosedPolicyEndpointDescriptor endpoint,
        TimeSpan duration,
        int baudRate = UsbObdAdapters.DefaultBaudRate) =>
        OpenAdapter(config, OpenScope.G3UsbObdRead, endpoint, duration, baudRate, checkCommands: null);

    /// <summary>
    /// Opens a USB OBD-II adapter to read modules that standard OBD does not reach (gate G4). The link accepts only the
    /// commands of <see cref="ElmEnhancedCommandGate"/>. Nothing in the app calls this yet.
    /// </summary>
    /// <param name="baudRate">The speed at which the adapter answered its check.</param>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    public static CarReaderTransport OpenUsbObdEnhancedRead(
        ClosedPolicyHostConfig config,
        ClosedPolicyEndpointDescriptor endpoint,
        TimeSpan duration,
        int baudRate = UsbObdAdapters.DefaultBaudRate) =>
        OpenAdapter(
            config, OpenScope.G4UsbObdEnhancedRead, endpoint, duration, baudRate,
            static (clock, deadline) => new ElmEnhancedCommandGate(clock, deadline).Encode);

    private static CarReaderTransport OpenAdapter(
        ClosedPolicyHostConfig config,
        OpenScope scope,
        ClosedPolicyEndpointDescriptor endpoint,
        TimeSpan duration,
        int baudRate,
        IReadOnlyList<string>? checkCommands) =>
        OpenAdapter(
            config, scope, endpoint, duration, baudRate,
            (clock, deadline) => new ApprovedCommandGate(genericAdapter: true, checkCommands, clock, deadline).Encode);

    /// <param name="gate">Makes the check every command passes, from the clock and the end of the permitted time.</param>
    private static CarReaderTransport OpenAdapter(
        ClosedPolicyHostConfig config,
        OpenScope scope,
        ClosedPolicyEndpointDescriptor endpoint,
        TimeSpan duration,
        int baudRate,
        Func<Func<DateTimeOffset>, DateTimeOffset, Func<string, byte[]>> gate)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        DateTimeOffset deadline = config.Clock() + duration;
        ClosedPolicyOpenResult result = ClosedPolicyAcquisitionHost.TryOpenRevalidated(config, scope, endpoint, duration, baudRate: baudRate);
        if (!result.IsAllowed || result.Transport is null || result.Lease is null)
        {
            string kind = OpenAuthorizer.RequiredRole(scope) == DeviceRole.BluetoothSerial ? "Bluetooth port" : "USB adapter";
            throw new OpenRefusedException(result.Decision.Reason, $"Not opened ({scope}): {Explain(result.Decision, kind)}");
        }

        return new CarReaderTransport(result.Transport, result.Lease, gate(config.Clock, deadline));
    }

    private static string Explain(OpenDecision decision, string kind) =>
        decision.Reason == OpenDenialReason.ArrivalUnavailable
            ? $"Windows did not report when this {kind} arrived, so the app cannot tell if the device is replaced. " +
              "Nothing was opened. Note this message for the developer; do not work around it."
            : decision.Message;

    public async ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byte[] bytes = _encode(commandWithTerminator);
        await _port.BaseStream
            .WriteAsync(bytes, cancellationToken)
            .AsTask()
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Windows serial reads ignore cancellation, so a timed-out read stays pending and its bytes go to the next call.
        _pendingRead ??= _port.BaseStream.ReadAsync(_buffer, CancellationToken.None).AsTask();
        int count = await _pendingRead.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? text = count == 0 ? null : Encoding.Latin1.GetString(_buffer, 0, count);
        _pendingRead = null;
        return text;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        _ = _pendingRead?.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        try
        {
            _port.Dispose();
        }
        finally
        {
            _lease.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
