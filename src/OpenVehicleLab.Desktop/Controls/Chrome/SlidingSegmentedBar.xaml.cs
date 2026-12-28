using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using OpenVehicleLab.Desktop.Themes;

namespace OpenVehicleLab.Desktop.Controls.Chrome;

/// <summary>Equal-width choices with one pill that slides under the selected one.</summary>
internal partial class SlidingSegmentedBar : UserControl
{
    private const double IndicatorInset = 2;

    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(
        nameof(Items), typeof(IReadOnlyList<SegmentItem>), typeof(SlidingSegmentedBar),
        new PropertyMetadata(Array.Empty<SegmentItem>(), static (sender, _) => ((SlidingSegmentedBar)sender).Rebuild()));

    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(SlidingSegmentedBar),
        new FrameworkPropertyMetadata(
            -1,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            static (sender, e) => ((SlidingSegmentedBar)sender).OnSelectedIndexChanged((int)e.OldValue),
            static (sender, value) => ((SlidingSegmentedBar)sender).Coerce((int)value)));

    private readonly List<RadioButton> _segments = [];

    public SlidingSegmentedBar()
    {
        InitializeComponent();
        Host.SizeChanged += (_, _) => MoveIndicator(slide: false);
    }

    public event EventHandler? SelectedIndexChanged;

    public IReadOnlyList<SegmentItem> Items
    {
        get => (IReadOnlyList<SegmentItem>)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    /// <summary>-1 means nothing is selected. A locked, disabled or unknown index is refused.</summary>
    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    internal IReadOnlyList<RadioButton> Segments => _segments;

    internal double SlotWidth => _segments.Count == 0 ? 0 : Host.ActualWidth / _segments.Count;

    /// <summary>Selects the next selectable segment to the left (-1) or right (+1), without wrapping.</summary>
    internal bool Step(int direction)
    {
        int start = SelectedIndex < 0 && direction < 0 ? Items.Count : SelectedIndex;
        for (int i = start + direction; i >= 0 && i < Items.Count; i += direction)
        {
            if (Items[i].IsSelectable)
            {
                SetCurrentValue(SelectedIndexProperty, i);
                return true;
            }
        }

        return false;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPreviewKeyDown(e);
        if (e.Key is Key.Left or Key.Right)
        {
            if (Step(e.Key == Key.Right ? 1 : -1))
            {
                _segments[SelectedIndex].Focus();
                // Hosts act on Click, so the keyboard has to raise it too.
                _segments[SelectedIndex].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }

            e.Handled = true;
        }
    }

    private bool IsSelectable(int index) => index >= 0 && index < Items.Count && Items[index].IsSelectable;

    private int Coerce(int requested)
    {
        // Before the items arrive any index may be pending; Rebuild checks it again.
        if (requested == -1 || Items.Count == 0 || IsSelectable(requested))
        {
            return requested;
        }

        int current = SelectedIndex;
        return IsSelectable(current) ? current : -1;
    }

    private void Rebuild()
    {
        _segments.Clear();
        Host.Children.Clear();
        for (int i = 0; i < Items.Count; i++)
        {
            RadioButton segment = CreateSegment(Items[i], i);
            _segments.Add(segment);
            Host.Children.Add(segment);
        }

        if (!IsSelectable(SelectedIndex))
        {
            SetCurrentValue(SelectedIndexProperty, -1);
        }

        Show();
        MoveIndicator(slide: false);
    }

    private RadioButton CreateSegment(SegmentItem item, int index)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (item.IsLocked)
        {
            var padlock = new ChromeIcon { Data = (Geometry)FindResource("IconLock"), Margin = new Thickness(0, 0, 5, 0) };
            padlock.SetResourceReference(ChromeIcon.StrokeProperty, "Muted");
            content.Children.Add(padlock);
        }

        content.Children.Add(new TextBlock { Text = item.Label, VerticalAlignment = VerticalAlignment.Center });

        var segment = new RadioButton
        {
            Content = content,
            Style = (Style)FindResource("Segment"),
            IsEnabled = item.IsSelectable,
            ToolTip = item.ToolTip,
        };
        ToolTipService.SetShowOnDisabled(segment, true);
        AutomationProperties.SetName(
            segment, item.AutomationName ?? item.Label + (item.IsLocked ? ", locked" : item.IsEnabled ? string.Empty : ", unavailable"));
        segment.Checked += (_, _) => SetCurrentValue(SelectedIndexProperty, index);
        return segment;
    }

    private void OnSelectedIndexChanged(int previous)
    {
        Show();
        MoveIndicator(slide: previous >= 0);
        SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Show()
    {
        for (int i = 0; i < _segments.Count; i++)
        {
            bool selected = i == SelectedIndex;
            _segments[i].IsChecked = selected;
            _segments[i].SetResourceReference(ForegroundProperty, selected ? "OnTeal" : Items[i].IsSelectable ? "Ink" : "Muted");
        }
    }

    private void MoveIndicator(bool slide)
    {
        bool shown = IsSelectable(SelectedIndex);
        Indicator.Visibility = shown ? Visibility.Visible : Visibility.Hidden;
        double from = IndicatorShift.X;
        double to = shown ? SlotWidth * SelectedIndex : 0;
        Indicator.Width = Math.Max(0, SlotWidth - (2 * IndicatorInset));

        IndicatorShift.BeginAnimation(TranslateTransform.XProperty, null);
        IndicatorShift.X = to;
        if (slide && shown && from != to && MotionTokens.IsMotionAllowed)
        {
            IndicatorShift.BeginAnimation(
                TranslateTransform.XProperty,
                new DoubleAnimation(from, to, MotionTokens.SlideIndicator)
                {
                    EasingFunction = MotionTokens.EaseOut(),
                    FillBehavior = FillBehavior.Stop,
                });
        }
    }
}
