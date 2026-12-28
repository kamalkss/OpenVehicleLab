using System.Diagnostics;
using System.Runtime.ExceptionServices;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Runs one synthetic acquisition over a caller-owned duplex stream and closes it on failure to unblock reads.</summary>
internal static class UsbSyntheticAcquisitionWorkflow
{
    private const int ExpectedObservations = 2;

    public static async Task<UsbCaptureWorkflowResult> RunAsync(
        Stream transport,
        ISessionStore store,
        string sessionId,
        Action closeTransport,
        CancellationToken cancellationToken,
        TimeSpan? cleanupDeadline = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(closeTransport);
        if (cleanupDeadline.HasValue && cleanupDeadline.Value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cleanupDeadline), "Cleanup deadline must be positive.");
        }

        if (!transport.CanRead || !transport.CanWrite)
        {
            throw new ArgumentException("The acquisition transport must support both reads and writes.", nameof(transport));
        }

        TimeSpan effectiveCleanupDeadline = cleanupDeadline ?? RecordingOptions.Default.CleanupDeadline;

        var firstReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signaledTransport = new ReadSignalingStream(transport, firstReadStarted);
        var source = new WireObservationSource(signaledTransport, new WireSessionOptions
        {
            LeaveStreamOpen = true,
            ExpectedOrigin = EvidenceOrigin.Synthetic,
            ProvenanceVerification = ProvenanceVerification.SyntheticDeclared,
            CompletionPolicy = WireCaptureCompletionPolicy.TerminalMessage,
            AcquisitionMethod = OpenVehicleLab.Core.Evidence.AcquisitionMethod.LiveAdapter,
            ExpectedObservationCount = ExpectedObservations,
            SourceId = "ovl.adapter.wire.usb-serial",
            SourceVersion = "1.0.0",
            GeneratorId = "ovl.firmware.synthetic-producer",
            GeneratorVersion = "1.0",
            ScenarioId = "usb-synthetic-two-observation-capture",
            ScenarioVersion = "1.0",
            Seed = 1UL,
            ReadBufferBytes = 256,
        });

        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<RecordingResult>? recording = null;
        UsbCaptureWorkflowResult? result = null;
        Exception? primaryException = null;
        var cleanupErrors = new List<Exception>();
        Stopwatch? triggerClock = null;
        try
        {
            // RecordingCoordinator creates the durable session before enumerating source.ReadAsync.
            recording = RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, sessionId, operationCts.Token);
            Task ready = await Task.WhenAny(firstReadStarted.Task, recording).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (ready == recording)
            {
                result = new UsbCaptureWorkflowResult(
                    await recording.ConfigureAwait(false),
                    TriggerSent: false,
                    signaledTransport.BytesRead,
                    TimeSpan.Zero);
            }
            else
            {
                await firstReadStarted.Task.ConfigureAwait(false);
                // Re-check cancellation and recorder completion immediately before writing the trigger.
                // This narrows the race window, though independent transport and recorder state are not atomic.
                cancellationToken.ThrowIfCancellationRequested();
                if (recording.IsCompleted)
                {
                    result = new UsbCaptureWorkflowResult(
                        await recording.ConfigureAwait(false),
                        TriggerSent: false,
                        signaledTransport.BytesRead,
                        TimeSpan.Zero);
                }
                else
                {
                    byte[] trigger = SyntheticControlRequest.CreateStartCapture();
                    triggerClock = Stopwatch.StartNew();
                    await transport.WriteAsync(trigger, cancellationToken).ConfigureAwait(false);
                    RecordingResult recordingResult = await recording.WaitAsync(cancellationToken).ConfigureAwait(false);
                    triggerClock.Stop();
                    result = new UsbCaptureWorkflowResult(
                        recordingResult,
                        TriggerSent: true,
                        signaledTransport.BytesRead,
                        triggerClock.Elapsed);
                }
            }
        }
        catch (Exception ex)
        {
            primaryException = ex;
        }
        finally
        {
            if (primaryException is not null)
            {
                try
                {
                    operationCts.Cancel();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    cleanupErrors.Add(new InvalidOperationException("Cancelling the acquisition operation failed.", ex));
                }

                try
                {
                    closeTransport();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    cleanupErrors.Add(new InvalidOperationException("Closing the acquisition transport during cleanup failed.", ex));
                }

                if (recording is not null)
                {
                    if (!recording.IsCompleted)
                    {
                        try
                        {
                            await recording.WaitAsync(effectiveCleanupDeadline, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (TimeoutException ex)
                        {
                            // Keep observing late faults so delayed termination never raises UnobservedTaskException;
                            // the recording task still owns its session lock until it finishes.
                            _ = recording.ContinueWith(
                                static t => _ = t.Exception,
                                CancellationToken.None,
                                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                                TaskScheduler.Default);
                            cleanupErrors.Add(new InvalidOperationException(
                                $"The recording task did not finish within the {effectiveCleanupDeadline.TotalSeconds:F1}s cleanup deadline.",
                                ex));
                        }
                        catch (OperationCanceledException) when (primaryException is OperationCanceledException && operationCts.IsCancellationRequested)
                        {
                            // Expected cancellation propagation while session initialization or recording was pending.
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            cleanupErrors.Add(new InvalidOperationException("The recording task did not complete cleanly during acquisition cleanup.", ex));
                        }
                    }
                    else if (recording.IsFaulted)
                    {
                        Exception? recordingFault = recording.Exception?.GetBaseException();
                        if (recordingFault is not null && !ReferenceEquals(recordingFault, primaryException))
                        {
                            cleanupErrors.Add(new InvalidOperationException("The recording task faulted during acquisition cleanup.", recordingFault));
                        }
                    }
                }
            }
            else if (result is not null
                && !AcquisitionRecordingAcceptance.IsSuccessful(result.Recording, ExpectedObservations))
            {
                try
                {
                    closeTransport();
                }
                catch (Exception ex)
                {
                    cleanupErrors.Add(new InvalidOperationException("Closing the unsuccessful acquisition transport failed.", ex));
                }
            }

            try
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                cleanupErrors.Add(new InvalidOperationException("Disposing the wire observation source failed.", ex));
            }
        }

        if (primaryException is not null)
        {
            if (cleanupErrors.Count > 0)
            {
                throw new AggregateException("Acquisition failed and one or more cleanup operations also failed.", [primaryException, .. cleanupErrors]);
            }

            ExceptionDispatchInfo.Capture(primaryException).Throw();
        }

        if (cleanupErrors.Count > 0)
        {
            throw new AggregateException("Acquisition cleanup failed after recording completed.", cleanupErrors);
        }

        return result ?? throw new InvalidOperationException("Acquisition workflow ended without a recording result.");
    }
}
