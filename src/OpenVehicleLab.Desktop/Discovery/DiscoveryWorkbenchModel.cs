using System.IO;
using System.Text;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Discovery;
using OpenVehicleLab.Core.Diagnostics.Import;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Discovery;

/// <summary>
/// Signal guesses for the open recording and the import of a signalset of the person. It reads saved recordings and the
/// chosen file only: no hardware and no permission file. The work runs on a worker thread; use it from one thread.
/// </summary>
public sealed class DiscoveryWorkbenchModel
{
    public const string Banner = "Unverified guesses from broadcast motion — verify before use.";

    private CancellationTokenSource? _work;
    private VehicleDefinitionPack? _pack;
    private IReadOnlyList<ObdbImportRow> _skipped = [];

    public event EventHandler? Changed;

    public bool IsBusy => _work is not null;

    public string StatusText { get; private set; } = "Open a recording to look for signals, or import a signalset file.";

    public IReadOnlyList<DiscoveryCandidateRow> Candidates { get; private set; } = [];

    public IReadOnlyList<ObdbImportRow> ImportRows => _pack is null ? _skipped : [.. _pack.Signals.Select(ObdbImportRow.From), .. _skipped];

    public bool CanSave => _pack is not null;

    public Task FindCandidatesAsync(LoadedDiagnosticSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Candidates = [];
        return RunAsync("Looking for signal candidates...", async stop =>
        {
            RecordedDiscoveryInputs inputs = await ReadAsync(session, stop).ConfigureAwait(false);
            DiscoveryCandidateRow[] rows =
            [
                .. CanBroadcastSignalFinder.Find(inputs.Frames, inputs.Anchors, inputs.TickRates).Candidates.Select(DiscoveryCandidateRow.From),
                .. IsoTpCaptureCorrelator.Correlate(inputs.Responses, inputs.Anchors, inputs.TickRates).Select(DiscoveryCandidateRow.From),
            ];
            return () =>
            {
                Candidates = rows;
                return rows.Length > 0 ? $"{rows.Length} candidates. None of them is verified."
                    : "No candidate. The recording needs broadcasts or 21/22 replies together with standard readings that change.";
            };
        });
    }

    public Task ImportAsync(string path, ObdbImportOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);
        (_pack, _skipped) = (null, []);
        return RunAsync("Reading the signalset...", _ =>
        {
            ObdbImportResult result = ObdbSignalsetFile.Import(path, options);
            return Task.FromResult<Func<string>>(() =>
            {
                (_pack, _skipped) = (result.Pack, [.. result.Skipped.Select(ObdbImportRow.From)]);
                return result.Pack is { } pack
                    ? $"Imported {pack.Signals.Length} level 0 candidates, skipped {result.Skipped.Length}."
                    : "Nothing was imported. " + string.Join(" ", result.Errors.Select(ShareSafeText.Scrub));
            });
        });
    }

    /// <summary>The dual-anchor check of one imported signal against the open recording.</summary>
    public Task CheckAsync(LoadedDiagnosticSession session, string signalId, string anchorSignal, string calibrationId)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (_pack is not { } pack || string.IsNullOrWhiteSpace(signalId) || string.IsNullOrWhiteSpace(anchorSignal) || string.IsNullOrWhiteSpace(calibrationId))
        {
            StatusText = "Import a file, choose an imported signal, a standard reading and the calibration ID first.";
            Changed?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        return RunAsync("Comparing with the recording...", async stop =>
        {
            SignalCheckOutcome outcome = RecordedSignalCheck.Run(
                pack, signalId, anchorSignal, calibrationId.Trim(), await ReadAsync(session, stop).ConfigureAwait(false));
            return () =>
            {
                _pack = outcome.Promoted ?? pack;
                return $"{(outcome.Passed ? "Passed" : "NOT passed")}: {outcome.Reason}";
            };
        });
    }

    /// <summary>Writes the imported definition. The save dialog has asked about an existing file.</summary>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (_pack is null)
        {
            return;
        }

        try
        {
            File.WriteAllText(path, VehicleDefinitionPackWriter.Write(_pack), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            StatusText = $"Definition saved as '{Path.GetFileName(path)}'.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            StatusText = "The definition could not be saved there.";
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Cancel() => _work?.Cancel();

    /// <summary>Forgets the candidates, for example because another recording was opened. The imported file stays.</summary>
    public void Clear()
    {
        Cancel();
        _work = null;
        Candidates = [];
        StatusText = "Ready.";
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Task<RecordedDiscoveryInputs> ReadAsync(LoadedDiagnosticSession session, CancellationToken stop)
    {
        var store = new SqliteSessionStore(session.WorkspaceRoot);
        return RecordedDiscoveryReader.ReadAsync(token => store.OpenTerminalSnapshotAsync(session.SessionId, cancellationToken: token), stop);
    }

    /// <param name="work">Runs on a worker and returns what to apply on the caller's thread, which gives the status.</param>
    private async Task RunAsync(string status, Func<CancellationToken, Task<Func<string>>> work)
    {
        Cancel();
        var own = new CancellationTokenSource();
        _work = own;
        StatusText = status;
        Changed?.Invoke(this, EventArgs.Empty);
        Func<string> apply;
        try
        {
            apply = await Task.Run(() => work(own.Token), own.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            apply = static () => "Cancelled.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            apply = static () => "The recording or file could not be read.";
        }

        // A newer task, or another recording, has taken over: this answer is thrown away.
        if (ReferenceEquals(_work, own))
        {
            _work = null;
            StatusText = apply();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        own.Dispose();
    }
}
