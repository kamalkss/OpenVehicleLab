using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.SensorCards;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Cockpit;

namespace OpenVehicleLab.Desktop;

/// <summary>The live values as sensor cards. It only reads what this monitor already received, and asks the car nothing.</summary>
public partial class AcquisitionMonitor
{
    /// <summary>A card for every sensor that is being read or that answered.</summary>
    internal IReadOnlyList<SensorCard> LiveCards()
    {
        ElmMonitorChannelItem[] channels = [.. _allChannels.Where(static c => c.IsSelectedForPolling || c.ChannelKey is not null)];
        HashSet<string> twice = [.. channels.GroupBy(static c => c.Operation.WireCommand, StringComparer.Ordinal).Where(static g => g.Count() > 1).Select(static g => g.Key)];
        return
        [
            .. channels.Select(c => LiveCard(c, twice.Contains(c.Operation.WireCommand)))
                .OrderBy(static c => c.Group).ThenBy(static c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(static c => c.Module, StringComparer.Ordinal),
        ];
    }

    /// <summary>Selects these values only, as far as the car says it has them. Only before a recording.</summary>
    internal void SelectOnly(IReadOnlyCollection<string> signals)
    {
        SelectAllChannels();
        foreach (ElmMonitorChannelItem channel in VisibleSelectableChannels())
        {
            channel.IsSelectedForPolling &= signals.Contains(channel.Operation.OperationId);
        }

        UpdateChannelSelectionSummary();
    }

    /// <summary>The newest valid number of each value, from the engine computer when two modules give it.</summary>
    internal IReadOnlyList<(string Signal, decimal Value, long Stamp)> LiveNumbers()
    {
        var numbers = new List<(string, decimal, long)>();
        foreach (var read in _allChannels.Where(static c => c.ChannelKey is not null)
            .GroupBy(static c => c.Operation.OperationId, StringComparer.Ordinal))
        {
            ElmMonitorChannelItem channel = read.FirstOrDefault(static c => c.SourceEcu == "7E8") ?? read.First();
            if (_freshnessTracker.GetBufferedSamples(channel.ChannelKey) is { IsEmpty: false } samples
                && samples[^1].Observation is { Measurement: { Validity: SampleValidity.Valid, Value: { IsInitialized: true } value } } newest)
            {
                numbers.Add((read.Key, decimal.Parse(DiagnosticSensorCatalogBuilder.FormatFixedPoint(value), NumberStyles.Number, CultureInfo.InvariantCulture), newest.RelativeTimestampTicks));
            }
        }

        return numbers;
    }

    /// <summary>The cockpit gauges from the values this monitor already received. Hidden until there is one.</summary>
    private void ShowCockpit()
    {
        CockpitLiveSample[] samples =
        [
            .. LiveNumbers().Select(n => new CockpitLiveSample(n.Signal, n.Value, _allChannels.Any(c =>
                c.ChannelKey is { } key && c.Operation.OperationId == n.Signal && _freshnessTracker.GetChannelSnapshot(key) is { IsStale: true }))),
        ];
        Cockpit.Show(samples.Length == 0 ? null : CockpitDashboardModel.FromLive(samples));
    }

    private SensorCard LiveCard(ElmMonitorChannelItem channel, bool nameModule)
    {
        ChannelFreshnessSnapshot? now = channel.ChannelKey is { } key ? _freshnessTracker.GetChannelSnapshot(key) : null;
        string name = SensorCardBuilder.NameOf(channel.ParameterId);
        SignalChartProjection graph = LiveChannelChartBuilder.Build(_freshnessTracker, channel.ChannelKey, name);
        string? number = now?.LatestValue is { IsInitialized: true } value ? DiagnosticSensorCatalogBuilder.FormatFixedPoint(value) : null;
        string? state = number is null && now?.LatestValidity is not null && channel.ChannelKey is not null
            && _freshnessTracker.GetBufferedSamples(channel.ChannelKey) is { IsEmpty: false } samples && samples[^1].Observation.Measurement is { } newest
                ? SensorCardBuilder.StateInWords(newest)
                : null;
        bool isNumber = now?.LowestValue is not null;
        return new SensorCard(
            channel.IsDynamicResponderEntry ? $"{channel.Operation.WireCommand}|{channel.SourceEcu}" : channel.Operation.WireCommand,
            channel.SignalId,
            name,
            nameModule && now is not null ? SensorCardBuilder.ModuleName(channel.SourceEcu) : null,
            SensorCardBuilder.GroupOf(channel.SignalId, now?.Unit),
            number ?? state,
            isNumber ? SensorCardBuilder.PlainUnit(graph.ValueUnit) : string.Empty,
            now?.LowestValue is { } lowest ? DiagnosticSensorCatalogBuilder.FormatFixedPoint(lowest) : null,
            now?.HighestValue is { } highest ? DiagnosticSensorCatalogBuilder.FormatFixedPoint(highest) : null,
            number is not null && now!.LatestAdapterStatus == ElmResponseStatus.PartialWithAdapterError ? "The adapter reported a problem with this answer." : null,
            number is null && state is null ? WhyNoLiveValue(now) : null,
            graph,
            SensorCardBuilder.WhyNoGraph(graph, isNumber))
        {
            Age = now?.Age is { } age ? Ago(age, now.IsStale) : null,
        };
    }

    private static string WhyNoLiveValue(ChannelFreshnessSnapshot? now) => now switch
    {
        null => "Waiting for the first answer.",
        { LatestAvailability: CapabilityAvailability.Unsupported } or { LatestQueryOutcome: DiagnosticQueryOutcome.UnsupportedOperation } =>
            "The car says it does not offer this.",
        { LatestValidity: SampleValidity.Timeout or SampleValidity.Missing } and not { LatestQueryOutcome: DiagnosticQueryOutcome.PositiveResponse } =>
            "Asked, but no answer.",
        { LatestQueryOutcome: DiagnosticQueryOutcome.PositiveResponse, LatestAdapterStatus: ElmResponseStatus.Ok, LatestValidity: not SampleValidity.Invalid } =>
            "It answered. The app shows this value after the reading.",
        _ => "The answer was damaged.",
    };

    private static string Ago(TimeSpan age, bool stopped)
    {
        string ago = age.TotalSeconds < 60
            ? string.Create(CultureInfo.InvariantCulture, $"{age.TotalSeconds:0} s ago")
            : string.Create(CultureInfo.InvariantCulture, $"{age.TotalMinutes:0} min ago");
        return stopped ? $"{ago}. The reading has stopped." : ago;
    }
}
