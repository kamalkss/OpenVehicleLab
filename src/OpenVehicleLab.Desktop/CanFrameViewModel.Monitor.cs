using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Dbc;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop;

/// <summary>By-ID view, DBC overlay and SavvyCAN export. All of it only reads.</summary>
public sealed partial class CanFrameViewModel
{
    private CanIdKey? _selectedId;
    private CanRawEnvelopeV1? _selectedFrame;
    private DbcDatabase? _dbc;
    private long _dbcGeneration;

    internal delegate Task<SavvyCanExportResult> SavvyCanExporter(string workspace, string sessionId, string outputDirectory, CancellationToken cancellationToken);

    internal SavvyCanExporter Exporter { get; set; } = DesktopSessionService.ExportSavvyCanAsync;

    internal Func<string, DbcParseResult> DbcReader { get; set; } = static path => DbcParser.LoadFromFile(path);

    public bool IsById { get; private set; }

    public CanByIdModel ById { get; } = new();

    /// <summary>Rows of the loaded recording, or of the frames that arrive now while nothing is loaded.</summary>
    public IReadOnlyList<CanIdRow> IdRows => _projection is not null ? ById.Rows : _captureController.ReadLiveIds();

    /// <summary>True while the rows come from a running capture and are not saved yet.</summary>
    public bool IsLive => _projection is null && _captureSnapshot.State is PassiveCanCaptureState.Starting or PassiveCanCaptureState.Capturing or PassiveCanCaptureState.Quiescing or PassiveCanCaptureState.Draining;

    public bool HasDbc => _dbc is not null;

    public string DbcStatus { get; private set; } = "No DBC file loaded. Bytes have no meaning here.";

    /// <summary>What the reader said about the last file, one line each.</summary>
    public IReadOnlyList<string> DbcMessages { get; private set; } = [];

    public string SignalsHeader { get; private set; } = string.Empty;

    public IReadOnlyList<CanSignalRow> Signals { get; private set; } = [];

    public string ExportStatus { get; private set; } = string.Empty;

    public void ShowById(bool byId)
    {
        IsById = byId;
        RefreshSignals();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SelectId(CanIdKey? id)
    {
        _selectedId = id;
        RefreshSignals();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool MoveTo(int position)
    {
        if (!ById.MoveTo(position))
        {
            return false;
        }

        RefreshSignals();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Moves by some stored frames. At the end of the loaded part of a long recording it reads the neighbouring part.</summary>
    public async Task<bool> StepAsync(int frames)
    {
        if (_projection is not { } part)
        {
            return false;
        }

        if (frames > 0 && ById.Position == ById.RowCount && HasLaterPart)
        {
            return await LoadPartAsync(new CanFrameProjectionOptions { FirstRetainedRow = part.FirstRow + part.Rows.Count }).ConfigureAwait(true)
                && (MoveTo(1) || ById.RowCount == 1);
        }

        // A loaded part is shown at its end, which is where a step back from the later part arrives.
        return frames < 0 && ById.Position <= 1 && part.FirstRow > 0
            ? await LoadPartAsync(new CanFrameProjectionOptions { FirstRetainedRow = Math.Max(0, part.FirstRow - _blockSize) }).ConfigureAwait(true)
            : MoveTo(ById.Position + frames);
    }

    /// <summary>Reads definitions from a DBC file on a worker thread. A refused file leaves the definitions in use as they were.</summary>
    public async Task<bool> LoadDbcAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        long generation = Interlocked.Increment(ref _dbcGeneration);
        Func<string, DbcParseResult> read = DbcReader;
        DbcParseResult result = await Task.Run(() => read(path)).ConfigureAwait(true);
        if (_disposed || generation != Interlocked.Read(ref _dbcGeneration))
        {
            return false;
        }

        DbcMessages = [.. result.Diagnostics.Select(static d => d.LineNumber > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{d.Severity}, line {d.LineNumber}: {d.Message}")
            : $"{d.Severity}: {d.Message}")];
        if (result.Database is { } database)
        {
            _dbc = database;
            DbcStatus = string.Create(
                CultureInfo.InvariantCulture,
                $"Definitions: '{database.SourceName}', {database.Messages.Length} messages, {database.Messages.Sum(static m => m.Signals.Length)} signals. Unconfirmed (Level 1): nobody has checked that this file fits the recording.");
        }
        else
        {
            DbcStatus = $"Refused: '{Path.GetFileName(path)}' was not loaded. " + (_dbc is null ? "No definitions are in use." : $"'{_dbc.SourceName}' stays in use.");
        }

        RefreshSignals();
        Changed?.Invoke(this, EventArgs.Empty);
        return result.IsSuccess;
    }

    public void ClearDbc()
    {
        Interlocked.Increment(ref _dbcGeneration);
        _dbc = null;
        DbcMessages = [];
        DbcStatus = "No DBC file loaded. Bytes have no meaning here.";
        RefreshSignals();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Exports the loaded recording into a new folder on a worker thread.</summary>
    public async Task<bool> ExportSavvyCanAsync(string outputDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        if (_loadedKey is not { } key)
        {
            ExportStatus = "No raw CAN session is loaded, so there is nothing to export.";
            Changed?.Invoke(this, EventArgs.Empty);
            return false;
        }

        SavvyCanExporter export = Exporter;
        string status;
        bool done = false;
        try
        {
            SavvyCanExportResult result = await Task
                .Run(() => export(key.Workspace, key.SessionId, outputDirectory, cancellationToken), cancellationToken)
                .ConfigureAwait(true);
            status = Describe(result);
            done = true;
        }
        catch (OperationCanceledException)
        {
            status = "Nothing was exported: cancelled.";
        }
        catch (Exception ex) when (ex is IOException or System.Data.Common.DbException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            status = $"Nothing was exported: {ex.Message}";
        }

        // The files stay, but a text about another recording would mislead.
        if (!_disposed && SameKey(_loadedKey, key))
        {
            ExportStatus = status;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return done;
    }

    private static string Describe(SavvyCanExportResult result)
    {
        string text = string.Create(CultureInfo.InvariantCulture, $"Exported {result.FrameCount} frames. Manifest: {result.ManifestFilePath}.");
        string[] leftOut =
        [
            .. Counted(result.RemoteRequestsLeftOut, "remote request"),
            .. Counted(result.ErrorFramesLeftOut, "error frame"),
            .. Counted(result.UnreadableRecords, "unreadable record"),
        ];
        if (leftOut.Length > 0)
        {
            text += $" Left out: {string.Join(", ", leftOut)}.";
        }

        if (result.Completeness != CompletenessStatus.Complete || result.GapRecordCount > 0 || result.KnownLostCount > 0)
        {
            text += string.Create(
                CultureInfo.InvariantCulture,
                $" WARNING: the recording is {result.Completeness} with {result.GapRecordCount} recorded losses; the CSV files cannot show them, the manifest does.");
        }

        return text + " Raw frames of a real car can contain private data. Check them before you share them.";
    }

    private static IEnumerable<string> Counted(long count, string what) =>
        count == 0 ? [] : [string.Create(CultureInfo.InvariantCulture, $"{count} {what}{(count == 1 ? string.Empty : "s")}")];

    private void LoadMonitor(CanFrameProjection projection)
    {
        _selectedFrame = null;
        ById.Load(projection);
        RefreshSignals();
    }

    private void ClearMonitor()
    {
        _selectedFrame = null;
        _selectedId = null;
        ExportStatus = string.Empty;
        ById.Load(null);
        RefreshSignals();
    }

    private void SelectFrame(CanRawEnvelopeV1? frame)
    {
        _selectedFrame = frame;
        RefreshSignals();
    }

    private void RefreshSignals()
    {
        CanRawEnvelopeV1? frame = !IsById ? _selectedFrame
            : _selectedId is { } id ? IdRows.FirstOrDefault(r => r.Key == id)?.Latest
            : null;
        Signals = [];
        if (_dbc is not { } dbc)
        {
            SignalsHeader = string.Empty;
            return;
        }

        if (frame is null || frame.IsErrorFrame)
        {
            SignalsHeader = IsById ? "Select an identifier with data to see its signals." : "Select a frame to see its signals.";
            return;
        }

        string idText = frame.IsExtended ? $"0x{frame.CanId:X8}" : $"0x{frame.CanId:X3}";
        if (dbc.Find(frame.CanId, frame.IsExtended) is not { } message)
        {
            SignalsHeader = $"'{dbc.SourceName}' has no definition for {idText}.";
            return;
        }

        SignalsHeader = $"{idText} as '{message.Name}' in '{dbc.SourceName}'";
        Signals = [.. message.Signals
            .Where(signal => DbcBitExtractor.IsPresent(frame, message, signal))
            .Select(signal => ToRow(frame, message, signal))];
    }

    private static CanSignalRow ToRow(CanRawEnvelopeV1 frame, DbcMessage message, DbcSignal signal)
    {
        DbcSignalReading reading = DbcBitExtractor.Read(frame, message, signal);
        string value = "Invalid";
        string state;
        if (reading.PhysicalValue is { } physical)
        {
            string number = Number(physical);
            value = reading.EnumLabel is { } label ? $"{label} ({number})" : number;
            state = reading.OutOfDeclaredRange
                ? $"⚠ Outside the declared range {Number(signal.Minimum)} to {Number(signal.Maximum)}"
                : "Decoded";
        }
        else
        {
            state = frame.IsRemoteRequest ? "No value: a remote request has no data"
                : frame.Data.Length < message.Dlc
                    ? string.Create(CultureInfo.InvariantCulture, $"No value: the frame has {frame.Data.Length} bytes, the definition needs {message.Dlc}")
                    : "No value: the number is too large";
        }

        return new CanSignalRow(
            signal.Name,
            value,
            signal.Unit,
            state,
            string.Create(CultureInfo.InvariantCulture, $"Unconfirmed (Level {signal.EvidenceLevel})"));
    }

    private static string Number(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
