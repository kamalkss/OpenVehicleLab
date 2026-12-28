using System.Windows;

namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>Where the plot sits and how time and value map onto it. An empty area means too small to plot.</summary>
internal readonly record struct TelemetryChartLayout(Rect Area, double MinTime, double MaxTime)
{
    private const double LegendRowHeight = 16;

    public static TelemetryChartLayout For(TelemetryChartData data, Size size)
    {
        double left = 64;
        double right = data.SharedValueAxis ? 20 : 64;
        double top = (LegendRows(data) * LegendRowHeight) + 8;
        const double bottom = 26;
        bool fits = data.Message is null && size.Width >= 140 && size.Height >= 80 && size.Height - top - bottom >= 40;
        Rect area = fits ? new Rect(left, top, size.Width - left - right, size.Height - top - bottom) : Rect.Empty;
        return new TelemetryChartLayout(area, data.MinTime, data.MaxTime);
    }

    /// <summary>One row for each series, and one for the notes when there is something to explain.</summary>
    public static int LegendRows(TelemetryChartData data) =>
        data.Series.Length + (data.WasTruncated || data.Series.Any(static s => s.Gaps.Length > 0 || s.Invalid.Length > 0) ? 1 : 0);

    private double TimeSpanOrOne => MaxTime > MinTime ? MaxTime - MinTime : 1;

    public double MapX(double time) => Area.Left + ((time - MinTime) / TimeSpanOrOne * Area.Width);

    public double TimeAt(double x) => MinTime + ((x - Area.Left) / Area.Width * TimeSpanOrOne);

    public double MapY(TelemetryChartSeries series, double value)
    {
        double span = series.MaxValue > series.MinValue ? series.MaxValue - series.MinValue : 1;
        return Area.Bottom - ((value - series.MinValue) / span * Area.Height);
    }

    /// <summary>Invalid samples sit on their own row above the time axis, one row per series.</summary>
    public double InvalidRow(int seriesIndex) => Area.Bottom - 8 - (seriesIndex * 12);

    public Point Locate(TelemetryChartData data, TelemetryChartSample sample) => new(
        MapX(sample.Point.TimeCoordinate),
        sample.IsValid ? MapY(data.Series[sample.SeriesIndex], sample.Point.Value) : InvalidRow(sample.SeriesIndex));
}
