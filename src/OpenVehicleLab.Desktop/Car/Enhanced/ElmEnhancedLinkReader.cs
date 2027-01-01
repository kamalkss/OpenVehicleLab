using System.Collections.Immutable;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>Through a Bluetooth LE or USB ELM327-type adapter. What it may read was fixed when it was opened.</summary>
internal sealed class ElmEnhancedLinkReader(ElmEnhancedReadExecutor executor) : IModuleFaultReader, ISensorReader, ITrialReader
{
    public Task<double?> ReadBatteryVoltageAsync(CancellationToken cancellationToken) =>
        executor.ReadBatteryVoltageAsync(cancellationToken);

    public Task<EnhancedReadOutcome> ReadStandardAsync(
        EnhancedTarget target, ImmutableArray<byte> request, CancellationToken cancellationToken) =>
        executor.ReadStandardAsync(target, request, cancellationToken);

    public Task<ImmutableArray<EnhancedReadOutcome>> ReadAsync(EnhancedTarget target, CancellationToken cancellationToken) =>
        executor.ReadModuleDtcsAsync(target, includeSnapshotsAndExtended: true, cancellationToken);

    public Task<EnhancedReadOutcome> ReadSignalAsync(
        EnhancedTarget target, ImmutableArray<byte> request, CancellationToken cancellationToken) =>
        executor.ReadSignalAsync(target, request, cancellationToken);

    public Task<ImmutableArray<EnhancedReadOutcome>> ReadCandidatePairAsync(byte anchorItem, CancellationToken cancellationToken) =>
        executor.ReadCandidatePairAsync(anchorItem, cancellationToken);

    public ValueTask DisposeAsync() => executor.DisposeAsync();
}
