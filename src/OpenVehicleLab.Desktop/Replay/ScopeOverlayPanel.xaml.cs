using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace OpenVehicleLab.Desktop.Replay;

/// <summary>The collapsible panel over <see cref="ScopeOverlayModel"/>. The replay tells it where the playhead is.</summary>
public partial class ScopeOverlayPanel : UserControl
{
    private (int Segment, long Ticks, long Rate)? _playhead;
    private string? _recording;

    public ScopeOverlayPanel()
    {
        InitializeComponent();
        LimitationText.Text = ScopeOverlayModel.Limitation;
        Model.Changed += (_, _) => Show();
        Show();
    }

    internal ScopeOverlayModel Model { get; } = new();

    internal Func<string?> PickScopeFile { get; set; } = static () =>
    {
        var dialog = new OpenFileDialog { Title = "Choose an oscilloscope CSV export", Filter = "CSV (*.csv)|*.csv" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    /// <summary>A capture belongs to one recording: it is forgotten when another one is shown.</summary>
    internal void Follow(string? recording)
    {
        if (recording != _recording)
        {
            _recording = recording;
            _playhead = null;
            OffsetBox.Text = "0";
            Model.Clear();
        }
    }

    internal void ShowPlayhead((int Segment, long Ticks, long Rate)? playhead)
    {
        _playhead = playhead;
        if (Panel.IsExpanded)
        {
            Show();
        }
    }

    private void Show()
    {
        ChannelGrid.ItemsSource = Model.Channels;
        ClearButton.IsEnabled = Model.HasCapture;
        LoadButton.IsEnabled = ApplyButton.IsEnabled = _playhead is not null;
        SampleGrid.ItemsSource = _playhead is { } at ? Model.RowsAround(at.Segment, at.Ticks, at.Rate) : [];
        StatusText.Text = _playhead is { } here && Model.Mismatch(here.Segment) is { } mismatch ? mismatch : Model.StatusText;
    }

    private void PanelExpanded(object sender, RoutedEventArgs e) => Show();

    private void LoadClicked(object sender, RoutedEventArgs e)
    {
        if (_playhead is { } at && PickScopeFile() is { } path)
        {
            Model.Load(path, at.Segment);
        }
    }

    private void ApplyClicked(object sender, RoutedEventArgs e)
    {
        if (_playhead is { } at)
        {
            Model.TrySetOffset(OffsetBox.Text, at.Segment);
        }
    }

    private void ClearClicked(object sender, RoutedEventArgs e)
    {
        OffsetBox.Text = "0";
        Model.Clear();
    }
}
