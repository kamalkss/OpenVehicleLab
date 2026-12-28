namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Session-scoped mutual-exclusion lease for one closed-policy USB/serial endpoint.
/// Releases ownership on <see cref="IDisposable.Dispose"/> unless quarantined due to an unblocked read on close.
/// </summary>
public interface IEndpointLease : IDisposable
{
    string LeaseId { get; }

    string OwnerId { get; }

    ClosedPolicyEndpointDescriptor Endpoint { get; }

    bool IsReleased { get; }

    bool IsQuarantined { get; }

    string? QuarantineReason { get; }

    void MarkQuarantined(string reason);
}

/// <summary>
/// Arbitrates exclusive endpoint ownership across callers (e.g. CLI and Desktop) and enforces quarantine
/// when a transport close fails to unblock a pending read within its deadline.
/// </summary>
public interface IEndpointLeaseRegistry
{
    bool TryAcquire(
        ClosedPolicyEndpointDescriptor endpoint,
        string ownerId,
        out IEndpointLease? lease,
        out string? conflictReason);

    bool IsLeased(string portOrDeviceInstanceId);

    bool IsQuarantined(string portOrDeviceInstanceId);

    bool TryResolveQuarantine(string portOrDeviceInstanceId);
}

public sealed class InProcessEndpointLeaseRegistry : IEndpointLeaseRegistry
{
    public static InProcessEndpointLeaseRegistry Shared { get; } = new();

    private readonly Lock _gate = new();
    private readonly Dictionary<string, LeaseRecord> _activeByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, QuarantineRecord> _quarantinedByKey = new(StringComparer.OrdinalIgnoreCase);

    public bool TryAcquire(
        ClosedPolicyEndpointDescriptor endpoint,
        string ownerId,
        out IEndpointLease? lease,
        out string? conflictReason)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        string[] keys = GetKeys(endpoint);
        if (keys.Length == 0)
        {
            lease = null;
            conflictReason = "Endpoint has neither a port name nor a device instance identifier.";
            return false;
        }

        lock (_gate)
        {
            foreach (string key in keys)
            {
                if (_quarantinedByKey.TryGetValue(key, out QuarantineRecord? quarantined))
                {
                    lease = null;
                    conflictReason = $"Endpoint '{key}' is quarantined due to faulted teardown ({quarantined.Reason}) and cannot be reused until resolved.";
                    return false;
                }

                if (_activeByKey.TryGetValue(key, out LeaseRecord? existing))
                {
                    lease = null;
                    conflictReason = $"Endpoint '{key}' is already leased by '{existing.OwnerId}' (lease {existing.LeaseId}).";
                    return false;
                }
            }

            var record = new LeaseRecord(
                this,
                Guid.NewGuid().ToString("N"),
                ownerId,
                endpoint,
                keys);

            foreach (string key in keys)
            {
                _activeByKey[key] = record;
            }

            lease = record;
            conflictReason = null;
            return true;
        }
    }

    public bool IsLeased(string portOrDeviceInstanceId)
    {
        if (string.IsNullOrWhiteSpace(portOrDeviceInstanceId))
        {
            return false;
        }

        lock (_gate)
        {
            return _activeByKey.ContainsKey(NormalizeKey(portOrDeviceInstanceId));
        }
    }

    public bool IsQuarantined(string portOrDeviceInstanceId)
    {
        if (string.IsNullOrWhiteSpace(portOrDeviceInstanceId))
        {
            return false;
        }

        lock (_gate)
        {
            return _quarantinedByKey.ContainsKey(NormalizeKey(portOrDeviceInstanceId));
        }
    }

    public bool TryResolveQuarantine(string portOrDeviceInstanceId)
    {
        if (string.IsNullOrWhiteSpace(portOrDeviceInstanceId))
        {
            return false;
        }

        string normalized = NormalizeKey(portOrDeviceInstanceId);
        lock (_gate)
        {
            if (!_quarantinedByKey.TryGetValue(normalized, out QuarantineRecord? record))
            {
                return false;
            }

            foreach (string key in record.Keys)
            {
                _quarantinedByKey.Remove(key);
            }

            return true;
        }
    }

    private void MarkQuarantined(LeaseRecord record, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        lock (_gate)
        {
            record.SetQuarantined(reason);
            var q = new QuarantineRecord(record.Keys, reason);
            foreach (string key in record.Keys)
            {
                _activeByKey.Remove(key);
                _quarantinedByKey[key] = q;
            }
        }
    }

    private void Release(LeaseRecord record)
    {
        lock (_gate)
        {
            if (record.IsReleased)
            {
                return;
            }

            record.SetReleased();
            if (record.IsQuarantined)
            {
                // Faulted ownership remains quarantined until explicitly resolved.
                return;
            }

            foreach (string key in record.Keys)
            {
                if (_activeByKey.TryGetValue(key, out LeaseRecord? active) && ReferenceEquals(active, record))
                {
                    _activeByKey.Remove(key);
                }
            }
        }
    }

    private static string[] GetKeys(ClosedPolicyEndpointDescriptor endpoint)
    {
        var list = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(endpoint.CurrentPort))
        {
            list.Add(NormalizeKey(endpoint.CurrentPort));
        }

        if (!string.IsNullOrWhiteSpace(endpoint.DeviceInstanceId))
        {
            string idKey = NormalizeKey(endpoint.DeviceInstanceId);
            if (!list.Contains(idKey, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(idKey);
            }
        }

        return [.. list];
    }

    private static string NormalizeKey(string value) => value.Trim();

    private sealed record QuarantineRecord(string[] Keys, string Reason);

    private sealed class LeaseRecord(
        InProcessEndpointLeaseRegistry registry,
        string leaseId,
        string ownerId,
        ClosedPolicyEndpointDescriptor endpoint,
        string[] keys) : IEndpointLease
    {
        public string LeaseId { get; } = leaseId;
        public string OwnerId { get; } = ownerId;
        public ClosedPolicyEndpointDescriptor Endpoint { get; } = endpoint;
        public string[] Keys { get; } = keys;
        public bool IsReleased { get; private set; }
        public bool IsQuarantined { get; private set; }
        public string? QuarantineReason { get; private set; }

        public void MarkQuarantined(string reason) => registry.MarkQuarantined(this, reason);

        public void Dispose() => registry.Release(this);

        internal void SetQuarantined(string reason)
        {
            IsQuarantined = true;
            QuarantineReason = reason;
        }

        internal void SetReleased() => IsReleased = true;
    }
}
