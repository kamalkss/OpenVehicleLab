using System.Collections.Immutable;
using System.IO;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Enhanced;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>
/// The list of modules and one scan over it, without any window. The permission is held by the link the reader was
/// opened with; nothing here opens one a second time.
/// </summary>
internal sealed class MultiModuleScanModel
{
    /// <summary>The longest one scan may hold the link.</summary>
    public static readonly TimeSpan SessionLimit = TimeSpan.FromMinutes(30);

    private MultiModuleScanRow[] _rows = [];

    public MultiModuleScanModel(CarBrandFamily family) => Choose(family);

    public event Action? Changed;

    public CarBrandFamily Family { get; private set; }

    public IReadOnlyList<MultiModuleScanRow> Rows => _rows;

    /// <summary>The person says the engine runs, so a low voltage does not stop the start.</summary>
    public bool EngineRunning { get; set; }

    /// <summary>Also read module IDs (09 04, 06, 0A) and standard fault codes (03, 07) from engine and gearbox.</summary>
    public bool StandardContext { get; set; } = true;

    /// <summary>Why the last scan ended early, or empty.</summary>
    public string Problem { get; internal set; } = string.Empty;

    public void Choose(CarBrandFamily family)
    {
        Family = family;
        _rows = [.. BrandSafeModuleCatalog.For(family).Select(static m => new MultiModuleScanRow(m))];
        Changed?.Invoke();
    }

    public void Include(int index, bool included) => Set(index, _rows[index] with { Included = included });

    internal void Set(int index, MultiModuleScanRow row)
    {
        _rows[index] = row;
        Changed?.Invoke();
    }

    /// <summary>Opens the link, asks the chosen modules in turn and saves every reply in a new recording.</summary>
    /// <param name="stop">Ends the scan after the module being asked. What was read stays saved.</param>
    /// <returns>The recording's name.</returns>
    public async Task<string> RunAsync(
        Func<CancellationToken, Task<IModuleFaultReader>> open, string scenarioId, string workspace, CancellationToken stop)
    {
        Problem = string.Empty;
        _rows = [.. _rows.Select(static r => new MultiModuleScanRow(r.Module, r.Included))];
        Changed?.Invoke();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(SessionLimit);

        // Opened and the battery checked first: when the scan may not start, no recording is made.
        IModuleFaultReader reader = await open(limit.Token);
        await using var source = new EnhancedRecording(reader, scenarioId, _ => AskAllAsync(reader, limit.Token));
        await BatteryGuard.RequireAsync(reader, EngineRunning, limit.Token);
        return await source.SaveAsync(workspace);
    }

    private static readonly ImmutableArray<ImmutableArray<byte>> ContextReads =
        [[0x09, 0x04], [0x09, 0x06], [0x09, 0x0A], [0x03], [0x07]];

    private async IAsyncEnumerable<ImmutableArray<EnhancedReadOutcome>> AskAllAsync(
        IModuleFaultReader reader, [EnumeratorCancellation] CancellationToken stop)
    {
        for (int index = 0; index < _rows.Length && !stop.IsCancellationRequested; index++)
        {
            if (!_rows[index].Included)
            {
                continue;
            }

            foreach (EnhancedReadOutcome outcome in await AskAsync(reader, index, stop))
            {
                yield return [outcome];
            }

            EnhancedTarget target = _rows[index].Module.Target;
            if (!StandardContext || !EnhancedReadGuard.IsPowertrain(target)
                || _rows[index].Status is MultiModuleScanStatus.Waiting or MultiModuleScanStatus.NoAnswer)
            {
                continue;
            }

            foreach (ImmutableArray<byte> request in ContextReads)
            {
                if (stop.IsCancellationRequested || await ContextAsync(reader, target, request, stop) is not { } outcome)
                {
                    break;
                }

                yield return [outcome];
            }
        }
    }

    private async Task<EnhancedReadOutcome?> ContextAsync(
        IModuleFaultReader reader, EnhancedTarget target, ImmutableArray<byte> request, CancellationToken stop)
    {
        try
        {
            return await reader.ReadStandardAsync(target, request, stop);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException ex)
        {
            Lost(ex.Message, 0);
            return null;
        }
    }

    private async Task<ImmutableArray<EnhancedReadOutcome>> AskAsync(IModuleFaultReader reader, int index, CancellationToken stop)
    {
        MultiModuleScanRow row = _rows[index];
        Set(index, row with { Status = MultiModuleScanStatus.Scanning });
        try
        {
            ImmutableArray<EnhancedReadOutcome> outcomes = await reader.ReadAsync(row.Module.Target, stop);
            Set(index, Result(row, outcomes));
            return outcomes;
        }
        catch (InvalidOperationException)
        {
            Set(index, row with { Status = MultiModuleScanStatus.Refused });
        }
        catch (OperationCanceledException)
        {
            Set(index, row);
        }
        catch (IOException ex)
        {
            Set(index, row with { Status = MultiModuleScanStatus.NoAnswer });
            Lost(ex.Message, index + 1);
        }

        return [];
    }

    // No second try: the link is closed, so the modules not yet asked stay as they are.
    private void Lost(string problem, int from)
    {
        Problem = problem;
        for (int rest = from; rest < _rows.Length; rest++)
        {
            if (_rows[rest].Status == MultiModuleScanStatus.Waiting)
            {
                Include(rest, false);
            }
        }
    }

    /// <summary>What the list of fault codes says about the module: 19 02, or the older 18 asked after a 7F 19 11.</summary>
    private static MultiModuleScanRow Result(MultiModuleScanRow row, ImmutableArray<EnhancedReadOutcome> outcomes)
    {
        // An older request without any answer says nothing, so the module's own "not supported" stands.
        bool kwp = outcomes.Length > 1 && outcomes[1].Record.RequestedService == 0x18
            && outcomes[1].Status is EnhancedReadStatus.Answered or EnhancedReadStatus.Refused;
        EnhancedReadOutcome list = outcomes[kwp ? 1 : 0];
        ImmutableArray<byte> reply = list.Record.ApplicationPayload;
        return list.Status switch
        {
            EnhancedReadStatus.Answered when kwp && KwpDtcDecoder.Parse(reply.AsSpan(), null) is { IsMalformed: false } parsed =>
                row with { Status = MultiModuleScanStatus.Answered, Codes = parsed.Codes.Length, Kwp = true },
            EnhancedReadStatus.Answered when !kwp =>
                row with { Status = MultiModuleScanStatus.Answered, Codes = Math.Max(0, (reply.Length - 3) / 4) },
            EnhancedReadStatus.Refused when reply is [0x7F, _, 0x33] => row with { Status = MultiModuleScanStatus.SecurityGateway },
            EnhancedReadStatus.Refused when reply is [0x7F, 0x18, 0x11] => row with { Status = MultiModuleScanStatus.NeitherSupported },
            EnhancedReadStatus.Refused when reply is [0x7F, _, 0x11] => row with { Status = MultiModuleScanStatus.NotSupported },
            EnhancedReadStatus.Refused or EnhancedReadStatus.Answered => row with { Status = MultiModuleScanStatus.Refused },
            _ => row with { Status = MultiModuleScanStatus.NoAnswer },
        };
    }
}
