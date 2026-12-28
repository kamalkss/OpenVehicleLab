using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Desktop.Controls.Instruments;

namespace OpenVehicleLab.Desktop.Cockpit;

/// <summary>The collapsible cockpit: up to six arc gauges and the misfire bars. It only shows what it is given.</summary>
internal partial class CockpitDashboardPanel : UserControl
{
    private const int MaxGauges = 6;

    /// <summary>The scales only place the arc. They are not limits of the car.</summary>
    private static readonly (string Title, string Unit, decimal Low, decimal High, Func<CockpitGaugeSnapshot, CockpitReading> Read)[] Dials =
    [
        ("Engine speed", "rpm", 0, 8000, static s => s.EngineRpm),
        ("Coolant", "degC", -40, 140, static s => s.CoolantTemp),
        ("LTFT bank 1", "%", -25, 25, static s => s.LtftBank1),
        ("LTFT bank 2", "%", -25, 25, static s => s.LtftBank2),
        ("Lambda", "lambda", 0.5m, 1.5m, static s => s.WidebandLambda),
        ("Voltage", "V", 8, 16, static s => s.BatteryVoltage),
        ("Fuel rail", "kPa", 0, 25000, static s => s.FuelRailPressure),
    ];

    private readonly Dictionary<string, ArcGaugeControl> _gauges = new(StringComparer.Ordinal);

    public CockpitDashboardPanel() => InitializeComponent();

    /// <summary>The gauge on screen with this title, or null.</summary>
    internal ArcGaugeControl? Gauge(string title) =>
        _gauges.TryGetValue(title, out ArcGaugeControl? gauge) && Gauges.Children.Contains(gauge) ? gauge : null;

    public void Show(CockpitGaugeSnapshot? snapshot)
    {
        Visibility = snapshot is null ? Visibility.Collapsed : Visibility.Visible;
        if (snapshot is null)
        {
            return;
        }

        var shown = new List<ArcGaugeControl>();
        var unread = new List<string>();
        foreach (var dial in Dials)
        {
            CockpitReading reading = dial.Read(snapshot);
            if (reading.State == GaugeVisualState.NotRead)
            {
                unread.Add(dial.Title);
                continue;
            }

            if (shown.Count == MaxGauges)
            {
                continue;
            }

            if (!_gauges.TryGetValue(dial.Title, out ArcGaugeControl? gauge))
            {
                _gauges[dial.Title] = gauge = new ArcGaugeControl { Title = dial.Title, Unit = dial.Unit };
            }

            gauge.ValueText = reading.Value?.ToString("0.##", CultureInfo.InvariantCulture) ?? ArcGaugeControl.NoValue;
            gauge.NormalizedFill = reading.Value is { } value ? (double)((value - dial.Low) / (dial.High - dial.Low)) : null;
            gauge.VisualState = reading.State;
            shown.Add(gauge);
        }

        // Rebuilt only when the set changes, so that scrubbing does not flicker.
        if (!shown.SequenceEqual(Gauges.Children.Cast<ArcGaugeControl>()))
        {
            Gauges.Children.Clear();
            shown.ForEach(g => Gauges.Children.Add(g));
        }

        MisfireBars.Visibility = snapshot.CylinderMisfires.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        MisfireBars.Show(snapshot.CylinderMisfires);
        var words = new List<string>();
        if (unread.Count > 0)
        {
            words.Add($"Not read: {string.Join(", ", unread)}.");
        }

        if (snapshot.IsAdapterVoltage)
        {
            words.Add("Voltage is measured by the adapter.");
        }

        words.Add(snapshot.CylinderMisfires.IsEmpty ? "Misfire counts not read." : "Misfire counts are the car's own, not tied to the playhead.");
        Note.Text = string.Join(" ", words);
    }
}
