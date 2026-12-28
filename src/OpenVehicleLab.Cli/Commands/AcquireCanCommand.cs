using System.Globalization;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>
/// Explicit, single-session Gate G1 passive CAN listen-only acquisition over an explicitly named Windows COM port.
/// Never auto-opens ports or sends CAN frames.
/// </summary>
internal static class AcquireCanCommand
{
    private const int DefaultDurationSeconds = 5;
    private const int MaxDurationSeconds = 300;
    private const int GraceStopTimeoutSeconds = 6;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, PhysicalOpenServices? services = null)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            output.WriteLine("Usage: ovl acquire-can --port <COMn> --bitrate <125000|250000|500000|1000000> --workspace <path> [--bus-id <1..255>] [--duration <seconds>] [--session <id>]");
            output.WriteLine($"Gate G1 bench passive CAN listen-only acquisition (default duration {DefaultDurationSeconds}s; zero CAN TX).");
            return ExitCodes.Success;
        }

        string? portName = null;
        string? workspace = null;
        string? sessionId = null;
        int bitrateBps = 500_000;
        byte busId = 1;
        int durationSeconds = DefaultDurationSeconds;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (CliArguments.IsHelpFlag(arg))
            {
                error.WriteLine("Unexpected extra arguments with help.");
                return ExitCodes.InvalidUsage;
            }

            if (arg is "--port" or "--workspace" or "--session" or "--bitrate" or "--bus-id" or "--duration")
            {
                if (!CliArguments.TryReadValue(args, ref i, arg, error, out string value))
                {
                    return ExitCodes.InvalidUsage;
                }

                switch (arg)
                {
                    case "--port":
                        portName = value;
                        break;
                    case "--workspace":
                        workspace = value;
                        break;
                    case "--session":
                        sessionId = value;
                        break;
                    case "--bitrate":
                        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out bitrateBps) ||
                            bitrateBps is not (125_000 or 250_000 or 500_000 or 1_000_000))
                        {
                            error.WriteLine($"Unsupported CAN bitrate '{value}'. Expected 125000, 250000, 500000, or 1000000.");
                            return ExitCodes.InvalidUsage;
                        }
                        break;
                    case "--bus-id":
                        if (!byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out busId) || busId == 0)
                        {
                            error.WriteLine($"Invalid '--bus-id' value '{value}'. Expected integer 1..255.");
                            return ExitCodes.InvalidUsage;
                        }
                        break;
                    case "--duration":
                        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out durationSeconds) ||
                            durationSeconds is <= 0 or > MaxDurationSeconds)
                        {
                            error.WriteLine($"Invalid '--duration' value '{value}'. Expected integer 1..{MaxDurationSeconds} seconds.");
                            return ExitCodes.InvalidUsage;
                        }
                        break;
                }

                continue;
            }

            error.WriteLine($"Unknown option '{arg}' for 'acquire-can'.");
            error.WriteLine("Run 'ovl acquire-can --help' for usage information.");
            return ExitCodes.InvalidUsage;
        }

        if (string.IsNullOrWhiteSpace(portName) || !portName.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("A specific port is required, for example '--port COM5'. No port is selected automatically.");
            return ExitCodes.InvalidUsage;
        }

        if (string.IsNullOrWhiteSpace(workspace))
        {
            error.WriteLine("Missing required '--workspace' option.");
            return ExitCodes.InvalidUsage;
        }

        if (!OperatingSystem.IsWindows())
        {
            error.WriteLine("The USB CAN acquisition command is supported only on Windows.");
            return ExitCodes.InvalidUsage;
        }

        string effectiveSessionId = sessionId ?? $"bench-can-{DateTime.UtcNow:yyyyMMddTHHmmssZ}";
        try
        {
            WorkspacePaths.ValidateSessionId(effectiveSessionId);
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Invalid session id '{effectiveSessionId}': {ex.Message}");
            return ExitCodes.InvalidUsage;
        }

        // The hard abort deadline is capture duration plus the grace period; the grant must outlast all of it.
        TimeSpan requiredGrantDuration = TimeSpan.FromSeconds(durationSeconds + GraceStopTimeoutSeconds);

        // Pre-open denial: no serial adapter exists before this decision allows the endpoint.
        services ??= PhysicalOpenServices.CreateDefault();
        OpenDecision decision = PhysicalOpenGate.Authorize(services, OpenScope.G1CanListenOnly, portName, requiredGrantDuration);
        if (!decision.IsAllowed)
        {
            PhysicalOpenGate.WriteDenial(error, decision);
            return ExitCodes.InvalidUsage;
        }

        var store = new SqliteSessionStore(workspace);
        OpenDecision fresh = PhysicalOpenGate.Revalidate(services, OpenScope.G1CanListenOnly, decision.Endpoint!, requiredGrantDuration);
        if (!fresh.IsAllowed)
        {
            PhysicalOpenGate.WriteDenial(error, fresh);
            return ExitCodes.InvalidUsage;
        }

        if (!PhysicalOpenGate.TryAcquireLease(services, fresh.Endpoint!, out OpenVehicleLab.Adapters.Wire.IEndpointLease? lease, out string? conflictReason) || lease is null)
        {
            PhysicalOpenGate.WriteDenial(error, OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, conflictReason ?? "The endpoint is already leased or quarantined."));
            return ExitCodes.InvalidUsage;
        }

        using OpenVehicleLab.Adapters.Wire.IEndpointLease endpointLease = lease;
        IOpenableTransport serial = services.TransportFactory.Create(portName, 65_536, 512);

        using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds));
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(durationSeconds + GraceStopTimeoutSeconds));
        var transportCloser = new IdempotentTransportCloser(serial.Dispose);
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            if (!stopCts.IsCancellationRequested)
            {
                stopCts.Cancel();
            }
            else
            {
                abortCts.Cancel();
            }
        };
        Console.CancelKeyPress += cancelHandler;
        CancellationTokenRegistration closeOnAbort = default;

        try
        {
            OpenDecision opened = PhysicalOpenGate.OpenRevalidated(services, OpenScope.G1CanListenOnly, decision.Endpoint!, requiredGrantDuration, serial, out bool portOpened, endpointLease);
            if (!opened.IsAllowed)
            {
                PhysicalOpenGate.WriteDenial(error, opened, portOpened);
                return ExitCodes.InvalidUsage;
            }

            if (serial.BytesToRead != 0)
            {
                error.WriteLine($"Refusing acquisition: {serial.BytesToRead} stale byte(s) were already buffered on {portName}. No input was discarded and no trigger was sent.");
                return ExitCodes.RecordingFailed;
            }

            closeOnAbort = abortCts.Token.Register(
                static state => ((IdempotentTransportCloser)state!).CloseSuppressingExceptions(),
                transportCloser);

            UsbCaptureWorkflowResult workflow = await CanBenchAcquisitionWorkflow.RunAsync(
                serial.BaseStream,
                store,
                effectiveSessionId,
                bitrateBps,
                busId,
                closeTransport: transportCloser.Close,
                captureStopToken: stopCts.Token,
                hardAbortToken: abortCts.Token).ConfigureAwait(false);

            if (!workflow.TriggerSent)
            {
                error.WriteLine($"Recording stopped before passive CAN start command was sent: {workflow.Recording.FailureDetail ?? workflow.Recording.OperationalOutcome.ToString()}.");
                return ExitCodes.RecordingFailed;
            }

            RecordingResult result = workflow.Recording;
            SessionInspectionSnapshot snapshot = await store.InspectAsync(effectiveSessionId).ConfigureAwait(false);
            output.WriteLine("OpenVehicleLab - Passive CAN Listen-Only Acquisition (Bench / Gate G1)");
            output.WriteLine($"Port: {portName} | Bitrate: {bitrateBps} bps | BusId: {busId}");
            output.WriteLine($"Session: {effectiveSessionId}");
            output.WriteLine($"Outcome: {result.OperationalOutcome} | Completeness: {snapshot.Completeness} ({string.Join(", ", snapshot.CompletenessReasons)})");
            output.WriteLine($"SQLite-committed CAN frames: {snapshot.ObservationCount.ToString(CultureInfo.InvariantCulture)} | Quality events: {snapshot.QualityEventCount}");
            output.WriteLine($"Host-delivered wire bytes: {workflow.HostDeliveredBytes} | Capture duration: {workflow.TriggerToRecordingDuration.TotalSeconds:F3}s");
            output.WriteLine($"Persistence: {WorkspacePaths.GetDatabasePath(workspace, effectiveSessionId)}");

            return result.FinalizationConfirmed && snapshot.Completeness == CompletenessStatus.Complete
                ? ExitCodes.Success
                : ExitCodes.RecordingFailed;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine($"Passive CAN acquisition aborted after exceeding grace deadline; any committed prefix remains preserved in '{effectiveSessionId}'.");
            return ExitCodes.RecordingFailed;
        }
        catch (AggregateException agg)
        {
            error.WriteLine($"Passive CAN acquisition failed: {AcquireCommand.FormatAcquisitionFailure(agg)}");
            return ExitCodes.RecordingFailed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            error.WriteLine($"Passive CAN acquisition failed: {AcquireCommand.FormatAcquisitionFailure(ex)}");
            return ExitCodes.RecordingFailed;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            await closeOnAbort.DisposeAsync().ConfigureAwait(false);
            transportCloser.CloseSuppressingExceptions();
            if (transportCloser.RecordedException is not null)
            {
                error.WriteLine($"Serial port cleanup error: {transportCloser.RecordedException.Message}");
            }
        }
    }
}
