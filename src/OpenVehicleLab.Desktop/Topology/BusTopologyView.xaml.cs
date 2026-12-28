using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.HealthCheck;
using OpenVehicleLab.Core.Diagnostics.Topology;

namespace OpenVehicleLab.Desktop.Topology;

/// <summary>The module map of one recording. Expert view only.</summary>
public partial class BusTopologyView : UserControl
{
    public BusTopologyView() => InitializeComponent();

    internal sealed record Row(
        string Module, string Health, string Role, string Protocols, int Answers, int Refusals, int NoAnswer, int Codes, string Software, string Warning);

    internal void Show(DiagnosticInvestigationReport report)
    {
        BusTopologyReport map = BusTopologyBuilder.Build(report);
        SystemHealthMatrix health = SystemHealthMatrixBuilder.Build(report);
        ModulesGrid.ItemsSource = map.Modules.Select(m => new Row(
            m.ModuleId, Words(health.Rows.First(r => r.ModuleId == m.ModuleId).Status), m.Role, string.Join(", ", m.Protocols), m.PositiveReplies, m.NegativeReplies, m.TimeoutOrMissingCount,
            m.DtcCount, string.Join(", ", m.CalibrationIds), m.IntermittentDropoutDetected ? "Stopped answering" : string.Empty)).ToList();

        VehicleFingerprint car = VehicleFingerprinter.Build(report);
        var lines = new List<string>(health.Links.Select(static l => $"Possible link in {l.ModuleId}: {l.Hint}"))
        {
            $"Address width: {car.CanIdWidth}",
            $"Software supplier by number: {car.EcuSupplierFamily}",
            $"Module names: {(car.EcuNames.IsEmpty ? "none read" : string.Join(", ", car.EcuNames))}",
            $"Check numbers: {(car.VerificationNumbers.IsEmpty ? "none read" : string.Join(", ", car.VerificationNumbers))}",
        };
        if (map.UnnamedNoAnswers > 0)
        {
            lines.Add($"Questions with no answer from any named module: {map.UnnamedNoAnswers}");
        }

        if (map.PassiveBus is { } bus)
        {
            lines.Add($"Raw CAN frames: {bus.Frames} with {bus.DistinctIds} different ids, {bus.LossEvents} loss events");
        }

        lines.AddRange(car.Warnings);
        FingerprintText.Text = string.Join(Environment.NewLine, lines);
    }

    private static string Words(SystemHealthStatus status) => status switch
    {
        SystemHealthStatus.FaultsPresent => "Fault codes reported",
        SystemHealthStatus.BorderlineOrFindings => "Findings to look at",
        SystemHealthStatus.NoFaultsObserved => "No faults observed",
        SystemHealthStatus.DroppedOut => "Stopped answering",
        _ => "Codes not read",
    };
}
