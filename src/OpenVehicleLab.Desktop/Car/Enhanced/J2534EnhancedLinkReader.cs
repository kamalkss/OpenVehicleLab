using System.Collections.Immutable;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>Through a J2534 Pass-Thru interface. Its calls block, so they run away from the window.</summary>
internal sealed class J2534EnhancedLinkReader(EnhancedReadExecutor executor) : IModuleFaultReader, ISensorReader, ITrialReader
{
    public Task<double?> ReadBatteryVoltageAsync(CancellationToken cancellationToken) =>
        Task.Run(executor.ReadBatteryVoltage, cancellationToken);

    public Task<EnhancedReadOutcome> ReadStandardAsync(
        EnhancedTarget target, ImmutableArray<byte> request, CancellationToken cancellationToken) =>
        Task.Run(() => executor.Read(target, request), cancellationToken);

    public Task<ImmutableArray<EnhancedReadOutcome>> ReadAsync(EnhancedTarget target, CancellationToken cancellationToken) => Task.Run(
        () => executor.ReadModuleDtcs(target, includeSnapshotsAndExtended: true, ElmEnhancedReadOptions.MaxFollowedDtcs),
        cancellationToken);

    public Task<EnhancedReadOutcome> ReadSignalAsync(
        EnhancedTarget target, ImmutableArray<byte> request, CancellationToken cancellationToken) =>
        Task.Run(() => executor.Read(target, request), cancellationToken);

    public Task<ImmutableArray<EnhancedReadOutcome>> ReadCandidatePairAsync(byte anchorItem, CancellationToken cancellationToken) =>
        Task.Run(() => executor.ReadCandidatePair(anchorItem), cancellationToken);

    public ValueTask DisposeAsync()
    {
        executor.Dispose();
        return ValueTask.CompletedTask;
    }
}
