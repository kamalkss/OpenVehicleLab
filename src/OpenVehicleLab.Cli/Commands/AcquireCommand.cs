using System.Globalization;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Explicit, single-session Windows USB serial acquisition; never runs during CLI startup.</summary>
internal static class AcquireCommand
{
    private const int ExpectedObservations = 2;
    private const int AcquisitionTimeoutSeconds = 30;

    /// <summary>A grant must outlast the whole run, whose hard deadline is the acquisition timeout.</summary>
    private static readonly TimeSpan RequiredGrantDuration = TimeSpan.FromSeconds(AcquisitionTimeoutSeconds);

    internal static string FormatAcquisitionFailure(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        return ex is AggregateException agg
            ? string.Join("; ", agg.Flatten().InnerExceptions.Select(static inner => inner.Message))
            : ex.Message;
    }

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, PhysicalOpenServices? services = null)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            output.WriteLine("Usage: ovl acquire --port <COMn> --workspace <path> [--session <id>]");
            output.WriteLine($"Captures exactly {ExpectedObservations} firmware-generated synthetic observations; default terminal deadline is {AcquisitionTimeoutSeconds}s.");
            return ExitCodes.Success;
        }

        string? portName = null;
        string? workspace = null;
        string? sessionId = null;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (CliArguments.IsHelpFlag(arg))
            {
                error.WriteLine("Unexpected extra arguments with help.");
                return ExitCodes.InvalidUsage;
            }

            if (arg is "--port" or "--workspace" or "--session")
            {
                if (!CliArguments.TryReadValue(args, ref i, arg, error, out string value))
                {
                    return ExitCodes.InvalidUsage;
                }

                switch (arg)
                {
                    case "--port": portName = value; break;
                    case "--workspace": workspace = value; break;
                    case "--session": sessionId = value; break;
                }

                continue;
            }

            error.WriteLine($"Unknown option '{arg}' for 'acquire'.");
            error.WriteLine("Run 'ovl acquire --help' for usage information.");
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
            error.WriteLine("The USB serial acquisition command is supported only on Windows.");
            return ExitCodes.InvalidUsage;
        }

        string effectiveSessionId = sessionId ?? $"usb-synthetic-{DateTime.UtcNow:yyyyMMddTHHmmssZ}";
        try
        {
            WorkspacePaths.ValidateSessionId(effectiveSessionId);
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Invalid session id '{effectiveSessionId}': {ex.Message}");
            return ExitCodes.InvalidUsage;
        }

        // Pre-open denial: no serial adapter exists before this decision allows the endpoint.
        services ??= PhysicalOpenServices.CreateDefault();
        OpenDecision decision = PhysicalOpenGate.Authorize(services, OpenScope.SyntheticUsb, portName, RequiredGrantDuration);
        if (!decision.IsAllowed)
        {
            PhysicalOpenGate.WriteDenial(error, decision);
            return ExitCodes.InvalidUsage;
        }

        var store = new SqliteSessionStore(workspace);
        OpenDecision fresh = PhysicalOpenGate.Revalidate(services, OpenScope.SyntheticUsb, decision.Endpoint!, RequiredGrantDuration);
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
        IOpenableTransport serial = services.TransportFactory.Create(portName, 4096, 256);

        using var acquisitionCts = new CancellationTokenSource(TimeSpan.FromSeconds(AcquisitionTimeoutSeconds));
        var transportCloser = new IdempotentTransportCloser(serial.Dispose);
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            acquisitionCts.Cancel();
        };
        Console.CancelKeyPress += cancelHandler;
        CancellationTokenRegistration closeOnCancellation = default;
        try
        {
            OpenDecision opened = PhysicalOpenGate.OpenRevalidated(services, OpenScope.SyntheticUsb, decision.Endpoint!, RequiredGrantDuration, serial, out bool portOpened, endpointLease);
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

            closeOnCancellation = acquisitionCts.Token.Register(
                static state => ((IdempotentTransportCloser)state!).CloseSuppressingExceptions(),
                transportCloser);

            UsbCaptureWorkflowResult workflow = await UsbSyntheticAcquisitionWorkflow.RunAsync(
                serial.BaseStream,
                store,
                effectiveSessionId,
                closeTransport: transportCloser.Close,
                cancellationToken: acquisitionCts.Token).ConfigureAwait(false);
            if (!workflow.TriggerSent)
            {
                error.WriteLine($"Recording stopped before the trigger was sent: {workflow.Recording.FailureDetail ?? workflow.Recording.OperationalOutcome.ToString()}.");
                return ExitCodes.RecordingFailed;
            }
            RecordingResult result = workflow.Recording;
            if (!AcquisitionRecordingAcceptance.IsSuccessful(result, ExpectedObservations))
            {
                error.WriteLine($"Synthetic USB capture incomplete: {result.FailureDetail ?? result.OperationalOutcome.ToString()}.");
                error.WriteLine($"Session: {result.SessionId}; committed observations: {result.CommittedObservationCount}; completeness: {result.Completeness}; reasons: {string.Join(", ", result.CompletenessReasons)}");
                return ExitCodes.RecordingFailed;
            }

            SessionInspectionSnapshot snapshot = await store.InspectAsync(effectiveSessionId).ConfigureAwait(false);
            AssembledEvidenceSession reopened = await store.ReadCommittedSessionAsync(effectiveSessionId).ConfigureAwait(false);
            AssembledRecord[] rawObservations = reopened.Records
                .Where(record => record.Kind == RecordKind.RawBytes)
                .ToArray();
            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(effectiveSessionId).ConfigureAwait(false);
            ReplaySummary replay = await ReplayEngine.ReplayAsync(reader, SyntheticDecoderRegistry.V1).ConfigureAwait(false);
            PersistedAcquisitionVerificationResult verification = PersistedAcquisitionVerifier.Verify(
                result,
                snapshot,
                reopened,
                replay);
            if (!verification.IsValid)
            {
                error.WriteLine($"Persisted USB evidence failed post-commit verification ({verification.Category}): {verification.Detail}");
                error.WriteLine($"Session: {effectiveSessionId}; inspected observations: {snapshot.ObservationCount}; replay observations: {replay.ObservationCount}; acquisition: {replay.AcquisitionMethod}; interpretation failures: {replay.FailedInterpretationCount}");
                return ExitCodes.RecordingFailed;
            }

            output.WriteLine("OpenVehicleLab - Synthetic USB Evidence Acquisition");
            output.WriteLine($"Port: {portName}");
            output.WriteLine($"Session: {effectiveSessionId}");
            output.WriteLine($"Origin / acquisition: {replay.Origin} / {replay.AcquisitionMethod}");
            output.WriteLine($"SQLite-committed observations: {snapshot.ObservationCount.ToString(CultureInfo.InvariantCulture)}");
            foreach (AssembledRecord observation in rawObservations)
            {
                output.WriteLine($"Raw observation: seq={observation.SourceSequence}; ticks={observation.Timestamp.Ticks}; format={observation.RawPayload!.FormatId}; bytes={Convert.ToHexString(observation.RawPayload.Bytes.AsSpan())}");
            }
            output.WriteLine($"Synthetic decoder: {replay.DecoderId} {replay.DecoderVersion}; interpreted: {replay.InterpretedRecordCount}; failures: {replay.FailedInterpretationCount}");
            output.WriteLine($"Evidence digest: {replay.EvidenceDigest}");
            output.WriteLine($"Completeness: {snapshot.Completeness}; reasons: {string.Join(", ", snapshot.CompletenessReasons)}");
            output.WriteLine($"Host-delivered wire bytes: {workflow.HostDeliveredBytes}; trigger-to-commit duration: {workflow.TriggerToRecordingDuration.TotalSeconds:F6}s");
            output.WriteLine("Rate is host-delivered wire bytes over trigger-to-SQLite-commit time; it is not one-way USB latency or the USB link's raw line rate.");
            output.WriteLine($"Persistence: {WorkspacePaths.GetDatabasePath(workspace, effectiveSessionId)}");
            output.WriteLine("Firmware stack and heap measurements: reported separately on UART0 by firmware diagnostics.");
            return ExitCodes.Success;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine($"Synthetic USB acquisition cancelled or exceeded {AcquisitionTimeoutSeconds}s. Any committed prefix remains in session '{effectiveSessionId}' and is incomplete; timeout is not success.");
            return ExitCodes.RecordingFailed;
        }
        catch (AggregateException agg)
        {
            error.WriteLine($"Synthetic USB acquisition failed: {FormatAcquisitionFailure(agg)}. The trigger is not retried automatically.");
            return ExitCodes.RecordingFailed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            error.WriteLine($"Synthetic USB acquisition failed: {FormatAcquisitionFailure(ex)}. The trigger is not retried automatically.");
            return ExitCodes.RecordingFailed;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            closeOnCancellation.Dispose();
            transportCloser.CloseSuppressingExceptions();
            if (transportCloser.RecordedException is not null)
            {
                error.WriteLine($"Serial port cleanup error: {transportCloser.RecordedException.Message}");
            }
        }
    }

    private const int MaxDescribedCauses = 8;
    private const int MaxDescribedChainDepth = 4;
    private const int MaxDescribedChars = 2_000;

    /// <summary>
    /// One-line operator diagnostic for a failure. An <see cref="AggregateException"/> (primary failure plus cleanup
    /// failures) lists every flattened inner message instead of only the generic wrapper text (F-FW2), and each
    /// message also lists its wrapped causes ("a &lt;- b"), because cleanup failures wrap the real transport error as an
    /// InnerException. Bounded in count, depth and total length; never prints stack traces.
    /// </summary>
    internal static string DescribeFailure(Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);
        string text;
        if (ex is AggregateException aggregate)
        {
            Exception[] causes = [.. aggregate.Flatten().InnerExceptions.Take(MaxDescribedCauses + 1)];
            string joined = string.Join("; ", causes.Take(MaxDescribedCauses).Select(DescribeChain));
            string more = causes.Length > MaxDescribedCauses ? "; ..." : string.Empty;
            text = causes.Length == 0 ? aggregate.Message : $"{WrapperText(aggregate)} [{joined}{more}]";
        }
        else
        {
            text = DescribeChain(ex);
        }

        return text.Length <= MaxDescribedChars ? text : text[..MaxDescribedChars] + "...";
    }

    // AggregateException.Message already appends " (inner1) (inner2)" for its direct inner exceptions (but not their
    // wrapped causes, not nested aggregates' causes, and with no bound). Strip that suffix so the wrapper text is not
    // printed twice next to the bounded, chain-aware list built by DescribeFailure.
    private static string WrapperText(AggregateException aggregate)
    {
        string message = aggregate.Message;
        if (aggregate.InnerExceptions.Count > 0)
        {
            int cut = message.IndexOf($" ({aggregate.InnerExceptions[0].Message})", StringComparison.Ordinal);
            if (cut > 0)
            {
                return message[..cut];
            }
        }

        return message;
    }

    private static string DescribeChain(Exception ex)
    {
        var parts = new List<string> { ex.Message };
        Exception? cause = ex.InnerException;
        for (int depth = 0; cause is not null && depth < MaxDescribedChainDepth; depth++)
        {
            parts.Add(cause.Message);
            cause = cause.InnerException;
        }

        return string.Join(" <- ", parts);
    }
}
