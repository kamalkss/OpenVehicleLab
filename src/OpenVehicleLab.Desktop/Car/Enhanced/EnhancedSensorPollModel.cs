using System.Collections.Immutable;
using System.IO;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>
/// Polls the chosen verified signals of one pack in turn, without any window. A signal that does not answer with a
/// value is not asked again. The permission is held by the link; nothing here opens one a second time.
/// </summary>
internal sealed class EnhancedSensorPollModel
{
    public static readonly TimeSpan SessionLimit = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Pace = TimeSpan.FromMilliseconds(100);
    private static readonly ImmutableArray<byte> ReadCalibration = [0x09, 0x04];

    private EnhancedSensorSelectionRow[] _rows = [];
    private VehicleDefinitionValidationResult? _definition;

    public event Action? Changed;

    public IReadOnlyList<EnhancedSensorSelectionRow> Rows => _rows;

    public bool EngineRunning { get; set; }

    /// <summary>How many replies of this run carried a value.</summary>
    public int Answers { get; private set; }

    /// <summary>Why the last run ended early, or empty.</summary>
    public string Problem { get; private set; } = string.Empty;

    public VehicleDefinitionValidationResult? Definition => _definition;

    public void Load(VehicleDefinitionValidationResult definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definition = definition;
        _rows = [.. definition.Pack!.Signals.Select(EnhancedSensorSelectionRow.From)];
        Changed?.Invoke();
    }

    public void Clear()
    {
        _definition = null;
        _rows = [];
        Changed?.Invoke();
    }

    public void Include(int index, bool included)
    {
        _rows[index] = _rows[index] with { Included = included && _rows[index].IsAskable };
        Changed?.Invoke();
    }

    /// <returns>The recording's name.</returns>
    /// <exception cref="InvalidOperationException">Nothing to ask, no permission, a low battery or another calibration.</exception>
    public async Task<string> RunAsync(
        Func<CancellationToken, Task<ISensorReader>> open, string scenarioId, string workspace, CancellationToken stop)
    {
        Problem = string.Empty;
        Answers = 0;
        VehicleDefinitionPack pack = _definition?.Pack ?? throw new InvalidOperationException("Choose a definition pack first.");
        List<VehicleSignalDefinition> chosen =
        [
            .. _rows.Where(static r => r is { IsAskable: true, Included: true })
                .Select(r => pack.Signals.First(s => s.SignalId == r.SignalId)),
        ];
        if (chosen.Count == 0)
        {
            throw new InvalidOperationException("No verified signal is chosen.");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(SessionLimit);
        ISensorReader reader = await open(limit.Token);
        List<EnhancedReadOutcome> first = [];
        await using var source = new EnhancedRecording(reader, scenarioId, _ => PollAsync(reader, chosen, first, limit.Token));
        await BatteryGuard.RequireAsync(reader, EngineRunning, limit.Token);
        await RequireCalibrationAsync(reader, pack.CalibrationRestriction, chosen, first, limit.Token);
        return await source.SaveAsync(workspace);
    }

    /// <summary>A pack bound to a calibration is only used when an engine or gearbox module of its signals names it.</summary>
    private static async Task RequireCalibrationAsync(
        ISensorReader reader, string? calibration, List<VehicleSignalDefinition> chosen, List<EnhancedReadOutcome> read,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(calibration))
        {
            return;
        }

        foreach (EnhancedTarget target in chosen.Select(static s => s.Target!).Distinct().Where(EnhancedReadGuard.IsPowertrain))
        {
            EnhancedReadOutcome outcome = await reader.ReadStandardAsync(target, ReadCalibration, cancellationToken);
            read.Add(outcome);
            if (ObdCalibrationId.TryParseResponse(outcome.Record.ApplicationPayload.AsSpan(), target.Module, out var found)
                && found.Any(c => c.Value.Equals(calibration, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }
        }

        throw new InvalidOperationException(
            $"The pack is bound to calibration {calibration}, and the car did not report it. Nothing was polled.");
    }

    private async IAsyncEnumerable<ImmutableArray<EnhancedReadOutcome>> PollAsync(
        ISensorReader reader, List<VehicleSignalDefinition> active, List<EnhancedReadOutcome> first,
        [EnumeratorCancellation] CancellationToken stop)
    {
        foreach (EnhancedReadOutcome outcome in first)
        {
            yield return [outcome];
        }

        for (int at = 0; active.Count > 0 && !stop.IsCancellationRequested;)
        {
            VehicleSignalDefinition signal = active[at % active.Count];
            if (await AskAsync(reader, signal, stop) is not { } outcome)
            {
                break;
            }

            yield return [outcome];
            if (outcome.Status == EnhancedReadStatus.Answered)
            {
                Answers++;
                at = (at % active.Count) + 1;
            }
            else
            {
                at %= active.Count;
                active.RemoveAt(at);
            }

            Changed?.Invoke();
            await Task.Delay(Pace, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }

        if (active.Count == 0)
        {
            Problem = "No chosen signal answers, so polling ended.";
        }
    }

    private async Task<EnhancedReadOutcome?> AskAsync(ISensorReader reader, VehicleSignalDefinition signal, CancellationToken stop)
    {
        try
        {
            return await reader.ReadSignalAsync(signal.Target!, [.. EnhancedSensorSelectionRow.RequestFor(signal)], stop);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException ex)
        {
            Problem = ex.Message;
            return null;
        }
    }
}
