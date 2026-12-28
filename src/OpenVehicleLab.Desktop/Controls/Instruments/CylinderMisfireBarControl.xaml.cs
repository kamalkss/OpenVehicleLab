using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;
using OpenVehicleLab.Desktop.Cockpit;

namespace OpenVehicleLab.Desktop.Controls.Instruments;

/// <summary>One bar for each cylinder that was read, with its exact count above it.</summary>
internal partial class CylinderMisfireBarControl : UserControl
{
    private const double Tallest = 56;

    public CylinderMisfireBarControl() => InitializeComponent();

    public void Show(IReadOnlyList<CylinderMisfireCount> cylinders)
    {
        ArgumentNullException.ThrowIfNull(cylinders);
        Bars.Children.Clear();
        int most = Math.Max(1, cylinders.Count == 0 ? 1 : cylinders.Max(static c => c.Count));
        foreach (CylinderMisfireCount cylinder in cylinders)
        {
            string tone = cylinder.State switch { GaugeVisualState.Caution => "Caution", GaugeVisualState.Fault => "Fault", _ => "Teal" };
            string count = cylinder.Count.ToString(CultureInfo.InvariantCulture);
            var bar = new Rectangle
            {
                Width = 18,
                Height = Math.Max(1, Tallest * cylinder.Count / most),
                RadiusX = 2,
                RadiusY = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
            };
            bar.SetResourceReference(Shape.FillProperty, tone);
            var above = new TextBlock { Text = count, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
            above.SetResourceReference(TextBlock.ForegroundProperty, cylinder.Count == 0 ? "Ink" : tone);
            string over = cylinder.State == GaugeVisualState.Fault ? " over limit" : string.Empty;
            var column = new StackPanel { Margin = new Thickness(5, 0, 5, 0) };
            column.Children.Add(above);
            column.Children.Add(new Grid { Height = Tallest, Children = { bar } });
            column.Children.Add(new TextBlock
            {
                Text = string.Create(CultureInfo.InvariantCulture, $"Cyl {cylinder.Cylinder}{over}"),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            AutomationProperties.SetName(column, string.Create(CultureInfo.InvariantCulture,
                $"Cylinder {cylinder.Cylinder}: {cylinder.Count} misfires{over}"));
            Bars.Children.Add(column);
        }
    }
}
