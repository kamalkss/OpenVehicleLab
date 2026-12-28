using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.KeyMoments;

namespace OpenVehicleLab.Desktop.Replay;

/// <summary>The key moments of the recording that replay shows.</summary>
internal static class KeyMomentsModel
{
    public static IReadOnlyList<KeyMomentRow> Rows(DiagnosticInvestigationReport report) =>
        [.. KeyMomentDetector.Detect(report).Select(static m => new KeyMomentRow(m))];
}
