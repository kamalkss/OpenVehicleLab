using System.Collections.Immutable;
using System.IO;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Discovery;
using OpenVehicleLab.Core.Diagnostics.Import;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>
/// One candidate signal read in turn with one standard value of its module, recorded and then checked. Only a passed
/// check gives a pack to save, and only that one signal is promoted in it.
/// </summary>
internal sealed class DualAnchorTrialModel
{
    private static readonly ImmutableArray<byte> ReadCalibration = [0x09, 0x04];

    /// <summary>The standard values a candidate can be compared with, by their mode 01 item.</summary>
    public static ImmutableArray<(string Signal, byte Item)> Anchors { get; } =
    [
        ("obd.coolant_temp", 0x05), ("obd.engine_speed", 0x0C), ("obd.vehicle_speed", 0x0D),
        ("obd.intake_air_temp", 0x0F), ("obd.control_module_voltage", 0x42),
    ];

    public bool EngineRunning { get; set; }

    public VehicleDefinitionValidationResult? Definition { get; private set; }

    public ImmutableArray<VehicleSignalDefinition> Candidates { get; private set; } = [];

    /// <summary>The check of the last trial, or null.</summary>
    public SignalCheckOutcome? Outcome { get; private set; }

    public string CalibrationId { get; private set; } = string.Empty;

    public string Problem { get; private set; } = string.Empty;

    public string ResultText
    {
        get
        {
            if (Outcome is null)
            {
                return string.Empty;
            }

            string counts = Outcome.Check is { } check ? $" {check.PairedSamples} paired, {check.Mismatches} mismatched." : " Nothing was paired.";
            string calibration = CalibrationId.Length > 0 ? CalibrationId : "none reported";
            return $"{(Outcome.Passed ? "Passed" : "NOT passed")}.{counts} Calibration: {calibration}. {Outcome.Reason}";
        }
    }

    public void Load(VehicleDefinitionValidationResult definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Definition = definition;
        Outcome = null;
        Candidates = [.. definition.Pack!.Signals.Where(s => Tried(definition, s.SignalId))];
    }

    public void Clear()
    {
        Definition = null;
        Candidates = [];
        Outcome = null;
    }

    /// <returns>The recording's name.</returns>
    /// <exception cref="InvalidOperationException">No permission, a low battery or a signal that may not be tried.</exception>
    public async Task<string> RunAsync(
        Func<CancellationToken, Task<ITrialReader>> open, string signalId, string anchorSignal, string scenarioId,
        string workspace, CancellationToken stop)
    {
        Outcome = null;
        CalibrationId = Problem = string.Empty;
        VehicleDefinitionPack pack = Definition?.Pack ?? throw new InvalidOperationException("Choose a definition pack first.");
        VehicleSignalDefinition signal = Candidates.FirstOrDefault(s => s.SignalId == signalId)
            ?? throw new InvalidOperationException("Choose one candidate signal.");
        byte item = Anchors.First(a => a.Signal == anchorSignal).Item;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(DualAnchorTrialPlan.MaxTrialDuration);
        ITrialReader reader = await open(limit.Token);
        await using var source = new EnhancedRecording(reader, scenarioId, _ => TrialAsync(reader, signal.Target!, item, limit.Token));
        await BatteryGuard.RequireAsync(reader, EngineRunning, limit.Token);
        string session = await source.SaveAsync(workspace);
        await CheckAsync(pack, signal, anchorSignal, workspace, session);
        return session;
    }

    /// <exception cref="InvalidOperationException">The last trial did not pass.</exception>
    public void SavePromoted(string path) => File.WriteAllText(path, VehicleDefinitionPackWriter.Write(
        Outcome?.Promoted ?? throw new InvalidOperationException("Only a passed trial gives a pack to save.")));

    private static bool Tried(VehicleDefinitionValidationResult definition, string signalId)
    {
        try
        {
            _ = DualAnchorTrialPlan.Create(definition, signalId, static () => DateTimeOffset.UtcNow);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private async IAsyncEnumerable<ImmutableArray<EnhancedReadOutcome>> TrialAsync(
        ITrialReader reader, EnhancedTarget target, byte item, [EnumeratorCancellation] CancellationToken stop)
    {
        if (EnhancedReadGuard.IsPowertrain(target) && await TryAsync(async () => [await reader.ReadStandardAsync(target, ReadCalibration, stop)])
            is [var calibration])
        {
            yield return [calibration];
        }

        for (int pair = 0; pair < DualAnchorTrialPlan.MaxTrialPairs && Problem.Length == 0 && !stop.IsCancellationRequested; pair++)
        {
            ImmutableArray<EnhancedReadOutcome> read = await TryAsync(() => reader.ReadCandidatePairAsync(item, stop));
            yield return read;

            // A candidate or anchor without a value is not asked again.
            if (read.IsEmpty || read.Any(static o => o.Status != EnhancedReadStatus.Answered))
            {
                break;
            }
        }
    }

    private async Task<ImmutableArray<EnhancedReadOutcome>> TryAsync(Func<Task<ImmutableArray<EnhancedReadOutcome>>> read)
    {
        try
        {
            return await read();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            Problem = ex.Message;
        }

        return [];
    }

    private async Task CheckAsync(
        VehicleDefinitionPack pack, VehicleSignalDefinition signal, string anchorSignal, string workspace, string session)
    {
        RecordedDiscoveryInputs inputs = await RecordedDiscoveryReader.ReadAsync(
            async token => await new SqliteSessionStore(workspace).OpenTerminalSnapshotAsync(session, readBatchSize: 256, cancellationToken: token));
        ImmutableArray<ObdCalibrationId> recorded = inputs.Report.CalibrationIds.IsDefault ? [] : inputs.Report.CalibrationIds;
        CalibrationId = recorded.FirstOrDefault(c => c.Part == 0x04 && signal.IsFrom(c.SourceEcu))?.Value ?? string.Empty;
        SignalCheckOutcome check = RecordedSignalCheck.Run(
            pack, signal.SignalId, anchorSignal, CalibrationId.Length > 0 ? CalibrationId : "none", inputs);
        Outcome = CalibrationId.Length > 0 ? check
            : check with { Promoted = null, Reason = "The module gave no calibration ID (09 04), so nothing can be bound to it." };
    }
}
