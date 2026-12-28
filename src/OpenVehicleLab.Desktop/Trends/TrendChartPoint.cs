namespace OpenVehicleLab.Desktop.Trends;

/// <summary>A point of the chart. X runs from 0 to 1 over the time shown, Y from 0 at the lowest value to 1 at the highest.</summary>
internal sealed record TrendChartPoint(double X, double Y, string SessionId, string Line, string Tip, bool IsPartial);
