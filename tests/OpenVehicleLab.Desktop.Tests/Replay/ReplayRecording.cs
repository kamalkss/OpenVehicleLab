using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Tests.Diagnostics;

namespace OpenVehicleLab.Desktop.Tests.Replay;

/// <summary>An invented recording with five signals in segment 1 and engine speed alone in segment 2.</summary>
internal static class ReplayRecording
{
    public static DiagnosticInvestigationReport Report()
    {
        var car = new SyntheticRecording();
        for (int i = 0; i < 5; i++)
        {
            car.Live(i, 0x0C, 0x0C, (byte)(i * 16)).Live(i, 0x05, 130).Live(i, 0x0D, (byte)i).Live(i, 0x11, (byte)i).Live(i, 0x04, (byte)i);
        }

        car.Segment(2);
        car.Live(0, 0x0C, 0x0C, 0x00).Live(1, 0x0C, 0x0C, 0x10);
        return car.Report(EvidenceOrigin.Synthetic);
    }

    public static DiagnosticSensorCatalogRow[] Rows(DiagnosticInvestigationReport report) => [.. DiagnosticSensorCatalogBuilder.Build(report)];

    public static DiagnosticSensorCatalogRow Row(DiagnosticSensorCatalogRow[] rows, byte pid) => rows.First(r => r.ServiceId == 0x01 && r.ParameterId == pid && r.ObservationCount > 0);
}
