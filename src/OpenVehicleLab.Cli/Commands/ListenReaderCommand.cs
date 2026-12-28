using System.ComponentModel;
using System.Globalization;
using System.Runtime.Versioning;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>
/// Desk bench only: records what the car reader board hears for a fixed time. It has no way to ask for a value, and
/// it opens a port only with a current local <see cref="OpenScope.BenchPretendCar"/> permission for that board and build.
/// </summary>
internal static class ListenReaderCommand
{
    private const int DefaultDurationSeconds = 60;
    private const int MaxDurationSeconds = 300;

    /// <summary>Covers setup, stopping and saving. The permission must last this much longer than the recording.</summary>
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(30);

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, ClosedPolicyHostConfig? host = null)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            output.WriteLine("Usage: ovl listen-reader --port <COMn> --workspace <path> [--duration <seconds>] [--session <id>]");
            output.WriteLine($"Desk bench only: record what the car reader board hears (default {DefaultDurationSeconds} s, at most {MaxDurationSeconds} s). It asks for nothing.");
            return ExitCodes.Success;
        }

        string? port = null;
        string? workspace = null;
        string sessionId = $"bench-reader-{DateTime.UtcNow:yyyyMMddTHHmmssZ}";
        int seconds = DefaultDurationSeconds;
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (option is not ("--port" or "--workspace" or "--duration" or "--session"))
            {
                error.WriteLine($"Unknown option '{option}' for 'listen-reader'.");
                error.WriteLine("Run 'ovl listen-reader --help' for usage information.");
                return ExitCodes.InvalidUsage;
            }

            if (!CliArguments.TryReadValue(args, ref i, option, error, out string value))
            {
                return ExitCodes.InvalidUsage;
            }

            switch (option)
            {
                case "--port":
                    port = value;
                    break;
                case "--workspace":
                    workspace = value;
                    break;
                case "--session":
                    sessionId = value;
                    break;
                default:
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) || seconds is < 1 or > MaxDurationSeconds)
                    {
                        error.WriteLine($"Invalid '--duration' value '{value}'. Expected 1 to {MaxDurationSeconds} seconds.");
                        return ExitCodes.InvalidUsage;
                    }

                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(port) || string.IsNullOrWhiteSpace(workspace))
        {
            error.WriteLine("Both '--port' and '--workspace' are required. No port is selected automatically.");
            return ExitCodes.InvalidUsage;
        }

        try
        {
            WorkspacePaths.ValidateSessionId(sessionId);
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Invalid session id '{sessionId}': {ex.Message}");
            return ExitCodes.InvalidUsage;
        }

        if (host is null)
        {
            if (!OperatingSystem.IsWindows())
            {
                error.WriteLine("Listening to the reader board is supported only on Windows.");
                return ExitCodes.InvalidUsage;
            }

            host = ClosedPolicyHostConfig.CreateCarReaderComposition(
                OpenPolicyLocation.DefaultPath(), new PresentPorts(), new SerialTransportFactory(), PhysicalOpenServices.CurrentBuildId(), ownerId: "cli");
        }

        var duration = TimeSpan.FromSeconds(seconds);
        CarReaderTransport link;
        try
        {
            ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.Select(host.Inventory, port, generation: 1);
            if (!selected.IsFound || selected.Descriptor is null)
            {
                error.WriteLine($"{selected.FailureMessage} No port was opened.");
                return ExitCodes.InvalidUsage;
            }

            link = CarReaderTransport.Open(host, CarReaderTarget.BenchPretendCar, selected.Descriptor, duration + Margin);
        }
        catch (UnauthorizedAccessException ex)
        {
            error.WriteLine(ex.Message);
            error.WriteLine($"Policy file: {OpenPolicyLocation.FileName} in the local OpenVehicleLab application-data folder (outside Git). This build id: {host.BuildId}.");
            return ExitCodes.InvalidUsage;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception)
        {
            error.WriteLine($"The board could not be opened: {ex.Message}");
            return ExitCodes.RecordingFailed;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += onCancel;
        try
        {
            // The car only picks 11-bit setup. The reader passes on both identifier sizes.
            await using var session = new ElmAcquisitionSession(
                ElmConnectionProfile.CreateCarListener(CarProfile.LexusIs250, CarReaderTarget.BenchPretendCar));
            await session.ConnectAsync(link, stop.Token).ConfigureAwait(false);
            output.WriteLine($"Listening on {port} for {seconds} s. Desk bench only. Press Ctrl+C to stop early.");

            var store = new SqliteSessionStore(workspace);
            RecordingResult result;
            await using (ElmObservationSource source = session.CreateListeningSource(duration, stop.Token))
            {
                result = await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.ForCarBroadcasts, sessionId).ConfigureAwait(false);
            }

            await using ICommittedEvidenceReader saved = await store.OpenTerminalSnapshotAsync(sessionId).ConfigureAwait(false);
            CanFrameProjectionSummary can = (await CanFrameProjection.BuildAsync(saved).ConfigureAwait(false)).Summary;
            output.WriteLine($"Session: {sessionId}");
            output.WriteLine($"Outcome: {result.OperationalOutcome} | Completeness: {result.Completeness}");
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Frames: {can.ValidFrameCount} | Different identifiers: {can.Keys.Length} | Lost: {result.KnownLostCount}{(result.HasUnknownLoss ? " or more" : string.Empty)}"));
            if (can.ValidFrameCount == 0)
            {
                output.WriteLine("No traffic heard. Check that the sender is powered and the wiring is right.");
            }

            if (result.FailureDetail is { } detail)
            {
                error.WriteLine(detail);
            }

            return result.FinalizationConfirmed && result.Completeness == CompletenessStatus.Complete
                ? ExitCodes.Success
                : ExitCodes.RecordingFailed;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            error.WriteLine($"Listening failed: {ex.Message}");
            return ExitCodes.RecordingFailed;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
            await link.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Read-only Plug and Play listing. Nothing is opened.</summary>
    [SupportedOSPlatform("windows")]
    private sealed class PresentPorts : IPnpPortInventoryProvider
    {
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() =>
            [.. SetupApiPortReader.ReadPresentPorts().Select(d => new PnpPortInventoryEntry(
                d.PortName, d.InstanceId, d.LastArrivalFileTime, d.ParentInstanceId, d.ParentLastArrivalFileTime))];
    }
}
