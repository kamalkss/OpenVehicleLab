using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Thread-safe per-(service, parameter, responder) capability tracker projecting <see cref="ParameterCapabilityView"/>
/// using <see cref="CapabilityEvidenceClassifier"/> without ever merging distinct ECUs or promoting unknown responders.
/// </summary>
public sealed class ChannelCapabilityTracker
{
    public const int DefaultFailThreshold = 3;

    private readonly object _gate = new();
    private readonly Dictionary<(byte Service, byte Parameter), ParameterBucket> _buckets = new();

    /// <summary>Clears all capability declarations and counters (for example on session switch).</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _buckets.Clear();
        }
    }

    /// <summary>
    /// Ingests per-responder PID support bitmap observations (e.g. <c>0100</c>, <c>0120</c>, <c>0140</c>)
    /// so each responding ECU retains its own <c>Declared</c> status per parameter.
    /// </summary>
    public void IngestDiscoveryObservations(IEnumerable<ElmAcquisitionObservation> discoveryObservations)
    {
        ArgumentNullException.ThrowIfNull(discoveryObservations);

        lock (_gate)
        {
            foreach (ElmAcquisitionObservation obs in discoveryObservations)
            {
                if (obs.AdapterStatus != ElmResponseStatus.Ok
                    || obs.QueryOutcome != DiagnosticQueryOutcome.PositiveResponse
                    || string.IsNullOrWhiteSpace(obs.RawTranscript))
                {
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = Convert.FromHexString(obs.RawTranscript.Trim());
                }
                catch (FormatException)
                {
                    continue;
                }

                if (!ObdPidDecoder.TryParseSupportedPidBitmap(bytes, out byte service, out byte rangeBase, out uint mask, out _))
                {
                    continue;
                }

                var responder = new ResponderId(obs.SourceEcu);
                if (responder.IsUnknown)
                {
                    continue;
                }

                for (int bit = 0; bit < 32; bit++)
                {
                    byte pid = (byte)(rangeBase + 1 + bit);
                    bool supported = (mask & (1U << (31 - bit))) != 0;
                    ParameterBucket bucket = GetOrCreateBucketLocked(service, pid);
                    ResponderEntry entry = bucket.GetOrCreateResponder(responder);
                    entry.Declared = entry.Declared.HasValue
                        ? entry.Declared.Value || supported
                        : supported;
                }
            }
        }
    }

    /// <summary>Explicitly records a per-responder declaration for a parameter.</summary>
    public void RecordDeclaration(byte service, byte parameter, ResponderId responder, bool declared)
    {
        if (responder.IsUnknown)
        {
            return;
        }

        lock (_gate)
        {
            ParameterBucket bucket = GetOrCreateBucketLocked(service, parameter);
            ResponderEntry entry = bucket.GetOrCreateResponder(responder);
            entry.Declared = declared;
        }
    }

    /// <summary>Ingests a live or replayed observation into the capability ledger.</summary>
    public void IngestObservation(ElmAcquisitionObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        if (observation.Operation.ExpectedService is not byte service
            || observation.Operation.ExpectedParameterId is not byte parameter)
        {
            return;
        }

        var responder = new ResponderId(observation.SourceEcu);
        bool isPositive = (observation.AdapterStatus == ElmResponseStatus.Ok
                           || observation.AdapterStatus == ElmResponseStatus.PartialWithAdapterError)
                          && observation.QueryOutcome == DiagnosticQueryOutcome.PositiveResponse
                          && observation.Measurement is { Validity: SampleValidity.Valid };

        lock (_gate)
        {
            ParameterBucket bucket = GetOrCreateBucketLocked(service, parameter);
            if (responder.IsUnknown)
            {
                if (isPositive)
                {
                    bucket.UnknownResponderPositiveCount++;
                }

                return;
            }

            ResponderEntry entry = bucket.GetOrCreateResponder(responder);
            if (isPositive)
            {
                entry.Positives++;
                entry.ConsecutiveFailures = 0;
            }
            else if (observation.QueryOutcome == DiagnosticQueryOutcome.UnsupportedOperation)
            {
                entry.Declared ??= false;
                entry.ConsecutiveFailures++;
            }
            else
            {
                entry.ConsecutiveFailures++;
            }
        }
    }

    /// <summary>Builds the current <see cref="ParameterCapabilityView"/> for <paramref name="service"/> and <paramref name="parameter"/>.</summary>
    public ParameterCapabilityView GetView(byte service, byte parameter, int failThreshold = DefaultFailThreshold)
    {
        lock (_gate)
        {
            if (!_buckets.TryGetValue((service, parameter), out ParameterBucket? bucket))
            {
                return ParameterCapabilityView.Build(service, parameter, [], 0, failThreshold);
            }

            return ParameterCapabilityView.Build(
                service,
                parameter,
                bucket.Responders.Select(static kvp => (kvp.Key, kvp.Value.Declared, kvp.Value.Positives, kvp.Value.ConsecutiveFailures)),
                bucket.UnknownResponderPositiveCount,
                failThreshold);
        }
    }

    /// <summary>Returns the classified <see cref="CapabilityEvidenceState"/> for a specific responder.</summary>
    public CapabilityEvidenceState GetResponderState(
        byte service,
        byte parameter,
        ResponderId responder,
        int failThreshold = DefaultFailThreshold)
    {
        ParameterCapabilityView view = GetView(service, parameter, failThreshold);
        return view.ForResponder(responder)?.State ?? CapabilityEvidenceState.Unknown;
    }

    private ParameterBucket GetOrCreateBucketLocked(byte service, byte parameter)
    {
        if (!_buckets.TryGetValue((service, parameter), out ParameterBucket? bucket))
        {
            bucket = new ParameterBucket();
            _buckets[(service, parameter)] = bucket;
        }

        return bucket;
    }

    private sealed class ParameterBucket
    {
        public Dictionary<ResponderId, ResponderEntry> Responders { get; } = new();
        public int UnknownResponderPositiveCount { get; set; }

        public ResponderEntry GetOrCreateResponder(ResponderId responder)
        {
            if (!Responders.TryGetValue(responder, out ResponderEntry? entry))
            {
                entry = new ResponderEntry();
                Responders[responder] = entry;
            }

            return entry;
        }
    }

    private sealed class ResponderEntry
    {
        public bool? Declared { get; set; }
        public int Positives { get; set; }
        public int ConsecutiveFailures { get; set; }
    }
}
