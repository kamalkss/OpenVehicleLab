using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Acquisition;

namespace OpenVehicleLab.Desktop;

/// <summary>Selectable channel item displayed in the Simulator / AcquisitionMonitor left pane.</summary>
public sealed class ElmMonitorChannelItem : INotifyPropertyChanged
{
    private bool _isSelectedForPolling;
    private bool _canModifySelection = true;
    private string _latestValueSummary = "(not sampled)";
    private string _discoveryLabel = "Not queried";
    private string _sourceEcu = "(pending)";
    private MeasurementChannelKey? _channelKey;

    public required ElmApprovedOperation Operation { get; init; }
    public required string SignalId { get; init; }
    public required string DisplayName { get; init; }
    public required byte ParameterId { get; init; }

    /// <summary>True when this row was dynamically added for an additional responding ECU or anonymous responder.</summary>
    internal bool IsDynamicResponderEntry { get; init; }

    /// <summary>Bound per-session, per-ECU channel identity once an observation has routed to this row.</summary>
    internal MeasurementChannelKey? ChannelKey
    {
        get => _channelKey;
        set
        {
            if (!Equals(_channelKey, value))
            {
                _channelKey = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsSelectedForPolling
    {
        get => _isSelectedForPolling;
        set
        {
            if (_isSelectedForPolling != value)
            {
                _isSelectedForPolling = value;
                OnPropertyChanged();
            }
        }
    }

    public bool CanModifySelection
    {
        get => _canModifySelection;
        set
        {
            if (_canModifySelection != value)
            {
                _canModifySelection = value;
                OnPropertyChanged();
            }
        }
    }

    public string DiscoveryLabel
    {
        get => _discoveryLabel;
        set
        {
            if (!string.Equals(_discoveryLabel, value, StringComparison.Ordinal))
            {
                _discoveryLabel = value;
                OnPropertyChanged();
            }
        }
    }

    public string SourceEcu
    {
        get => _sourceEcu;
        set
        {
            if (!string.Equals(_sourceEcu, value, StringComparison.Ordinal))
            {
                _sourceEcu = value;
                OnPropertyChanged();
            }
        }
    }

    public string LatestValueSummary
    {
        get => _latestValueSummary;
        set
        {
            if (!string.Equals(_latestValueSummary, value, StringComparison.Ordinal))
            {
                _latestValueSummary = value;
                OnPropertyChanged();
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
