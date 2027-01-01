using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Discovery;

namespace OpenVehicleLab.Core.Diagnostics.Import;

/// <summary>
/// The dual-anchor check of one candidate signal against a saved recording: the signal is worked out from the recorded
/// replies of its module and compared with a standard reading of the same module.
/// </summary>
public static class RecordedSignalCheck
{
    public static SignalCheckOutcome Run(
        VehicleDefinitionPack pack, string signalId, string anchorSignal, string calibrationId, RecordedDiscoveryInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(signalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(anchorSignal);
        ArgumentException.ThrowIfNullOrWhiteSpace(calibrationId);
        if (pack.Signals.FirstOrDefault(s => s.SignalId == signalId) is not { } signal)
        {
            return Refused("The pack has no signal of that name.");
        }

        if (signal.Module is not { } module || signal.ServiceId is not (0x21 or 0x22))
        {
            return Refused("Only a 21 or 22 signal of one named module can be checked.");
        }

        if (!RecordedCalibrationAllows(inputs.Report, calibrationId))
        {
            return Refused("The recording names another calibration.");
        }

        ImmutableArray<ReferenceSample> decoded = Decode(signal, module, inputs.Responses);
        if (decoded.IsEmpty)
        {
            return Refused("0 paired readings: the recording holds no usable reply for this signal.");
        }

        DualAnchorResult result = DualAnchorVerifier.Verify(decoded, ReferenceSample.From(inputs.Report, [anchorSignal]), inputs.TickRates);
        if (!result.Passed)
        {
            return new(null, result.Reason, result);
        }

        return DualAnchorVerifier.Promote(pack, signalId, anchorSignal, result, calibrationId) is { } promoted
            ? new(promoted, string.Create(CultureInfo.InvariantCulture, $"{result.PairedSamples} paired readings agreed."), result)
            : Refused("The pack is bound to another calibration.");
    }

    private static SignalCheckOutcome Refused(string reason) => new(null, reason);

    // A recording that names no calibration leaves it to the person's word.
    private static bool RecordedCalibrationAllows(DiagnosticInvestigationReport report, string calibrationId)
    {
        ImmutableArray<ObdCalibrationId> recorded = report.CalibrationIds.IsDefault ? [] : report.CalibrationIds;
        ObdCalibrationId[] names = [.. recorded.Where(static c => c.Part == 0x04)];
        return names.Length == 0 || names.Any(c => c.Value.Equals(calibrationId, StringComparison.OrdinalIgnoreCase));
    }

    private static ImmutableArray<ReferenceSample> Decode(
        VehicleSignalDefinition signal, string module, ImmutableArray<ObservedResponse> responses)
    {
        var decoded = ImmutableArray.CreateBuilder<ReferenceSample>();
        foreach (ObservedResponse response in responses)
        {
            if (response.Service == signal.ServiceId && response.Identifier == signal.DataIdentifier
                && string.Equals(response.Module, module, StringComparison.OrdinalIgnoreCase)
                && signal.TryDecodeDataBytes(response.Data.AsSpan(), out _, out decimal? value, out _))
            {
                decoded.Add(new(signal.SignalId, module, response.ClockSegmentId, response.Ticks, value!.Value));
            }
        }

        return decoded.ToImmutable();
    }
}
