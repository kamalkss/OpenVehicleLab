using System.Windows.Media;

namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>The theme brushes one render uses.</summary>
internal sealed record TelemetryChartTheme(
    Brush Surface,
    Brush Grid,
    Brush Axis,
    Brush Ink,
    Brush SeriesA,
    Brush SeriesB,
    Brush Gap,
    Brush Invalid,
    Brush Card,
    Brush CardLine,
    Brush Focus,
    Brush SeriesC,
    Brush SeriesD)
{
    public Brush Series(int index) => index switch { 0 => SeriesA, 1 => SeriesB, 2 => SeriesC, _ => SeriesD };
}
