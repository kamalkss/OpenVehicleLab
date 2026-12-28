using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire;

public sealed record BleHostConfig(
    ClosedPolicyCompositionMode CompositionMode,
    string PolicyPath,
    IBleAdapterInventoryProvider Inventory,
    IBleGattLinkFactory LinkFactory,
    IEndpointLeaseRegistry LeaseRegistry,
    Func<DateTimeOffset> Clock,
    string BuildId,
    string OwnerId)
{
    /// <summary>The limit for each step of connecting. Windows itself can take many seconds.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Searches the air for adapters. Null means that only paired devices can be listed.</summary>
    public IBleScanner? Scanner { get; init; }
}

/// <param name="Link">Connected, but nothing has been written to it. The caller owns it and the lease.</param>
public sealed record BleOpenResult(OpenDecision Decision, IBleGattLink? Link = null, IEndpointLease? Lease = null, BleGattProfile? Profile = null)
{
    public bool IsAllowed => Decision.IsAllowed;
}

/// <summary>
/// The open gate for Bluetooth LE adapters. It follows <see cref="ClosedPolicyAcquisitionHost"/>: the permission and
/// the device are checked before a link is made, again before it connects, and again once it has connected.
/// </summary>
public static class BleAcquisitionHost
{
    /// <exception cref="IOException">The open was allowed, but the device could not be reached.</exception>
    public static async Task<BleOpenResult> TryOpenAsync(
        BleHostConfig config,
        OpenScope scope,
        BleEndpoint selected,
        TimeSpan requiredDuration,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(selected);
        if (scope is not (OpenScope.G3BleAdapter or OpenScope.G3BleRead or OpenScope.G4BleEnhancedRead))
        {
            return Denied(OpenDenialReason.RoleMismatch, "This permission is not for a Bluetooth LE adapter.");
        }

        if (config.CompositionMode != ClosedPolicyCompositionMode.ApprovedCarReader)
        {
            return Denied(OpenDenialReason.ScopeNotGranted, "Physical acquisition is locked closed-by-default in ordinary builds.");
        }

        OpenDecision decision = await AuthorizeAsync().ConfigureAwait(false);
        if (!decision.IsAllowed)
        {
            return new BleOpenResult(decision);
        }

        // The registry's own message names the device's address, so it is not passed on.
        var key = new ClosedPolicyEndpointDescriptor(DeviceRole.BluetoothLeGatt, selected.DeviceIdentity, null, selected.DeviceIdentity!, 1);
        if (!config.LeaseRegistry.TryAcquire(key, config.OwnerId, out IEndpointLease? lease, out _) || lease is null)
        {
            return Denied(OpenDenialReason.EndpointAmbiguous, "This adapter is already in use by the app.");
        }

        IBleGattLink? link = null;
        BleOpenResult? result = null;
        try
        {
            link = config.LinkFactory.Create(selected);
            decision = await AuthorizeAsync().ConfigureAwait(false);
            if (!decision.IsAllowed)
            {
                return new BleOpenResult(decision);
            }

            BlePeer peer = await WithinAsync(link.ConnectAsync, config.ConnectTimeout, cancellationToken).ConfigureAwait(false);
            decision = await AuthorizeAsync().ConfigureAwait(false);
            if (!decision.IsAllowed)
            {
                return new BleOpenResult(decision);
            }

            string? reached = BleEndpoint.From(new BleInventoryEntry(selected.WindowsId, peer.Address, string.Empty, peer.IsPaired, null)).DeviceIdentity;
            if (!selected.IsFoundBySearch && !peer.IsPaired)
            {
                return Denied(OpenDenialReason.NotPaired, NotPairedMessage);
            }

            if (!string.Equals(reached, selected.DeviceIdentity, StringComparison.OrdinalIgnoreCase))
            {
                return Denied(OpenDenialReason.IdentityMismatch, "The device that answered is not the one you chose.");
            }

            if (BleGattProfiles.Find(peer.Services) is not { } profile)
            {
                return Denied(
                    OpenDenialReason.ProfileNotReviewed,
                    "This device does not offer a Bluetooth LE service the app knows, so nothing was sent to it. It may not be an OBD adapter.");
            }

            result = new BleOpenResult(decision, link, lease, profile);
            return result;
        }
        finally
        {
            if (result is null)
            {
                try
                {
                    if (link is not null)
                    {
                        await link.DisposeAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    lease.Dispose();
                }
            }
        }

        async Task<OpenDecision> AuthorizeAsync() => BleEndpointSelector.Authorize(
            OpenPolicy.Load(config.PolicyPath),
            scope,
            config.BuildId,
            config.Clock(),
            selected,
            selected.IsFoundBySearch ? [] : await BleEndpointSelector.ReadAsync(config.Inventory, cancellationToken).ConfigureAwait(false),
            requiredDuration);
    }

    private const string NotPairedMessage = "The adapter is not paired with this PC. Pair it in Windows first.";

    /// <summary>Runs one connection step with a time limit, so an adapter that has gone away cannot hold up the app.</summary>
    internal static async Task<T> WithinAsync<T>(Func<CancellationToken, Task<T>> step, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(timeout);
        try
        {
            return await step(limited.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The adapter did not connect in time. Check that it has power and is in range.");
        }
    }

    private static BleOpenResult Denied(OpenDenialReason reason, string message) => new(OpenDecision.Deny(reason, message));

    /// <summary>Compares the chosen device with what Windows lists now, then asks the shared authorizer.</summary>
    internal static class BleEndpointSelector
    {
        /// <summary>Null when Windows could not give a list.</summary>
        public static async Task<IReadOnlyList<BleInventoryEntry>?> ReadAsync(IBleAdapterInventoryProvider inventory, CancellationToken cancellationToken)
        {
            try
            {
                return await inventory.ReadPairedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                return null;
            }
        }

        /// <summary>What is wrong with a listed device before any permission is looked at.</summary>
        public static OpenDenialReason ProblemWith(BleInventoryEntry entry, IReadOnlyList<BleInventoryEntry> all) =>
            !entry.IsPaired ? OpenDenialReason.NotPaired
            : BleEndpoint.From(entry).DeviceIdentity is null ? OpenDenialReason.IdentityUnavailable
            : all.Count(e => e.Address == entry.Address) > 1 ? OpenDenialReason.EndpointAmbiguous
            : string.IsNullOrWhiteSpace(entry.ArrivalStamp) ? OpenDenialReason.ArrivalUnavailable
            : OpenDenialReason.None;

        public static OpenDecision Authorize(
            OpenPolicy policy,
            OpenScope scope,
            string buildId,
            DateTimeOffset nowUtc,
            BleEndpoint selected,
            IReadOnlyList<BleInventoryEntry>? entries,
            TimeSpan requiredDuration)
        {
            if (string.IsNullOrWhiteSpace(selected.DeviceIdentity))
            {
                return OpenDecision.Deny(OpenDenialReason.IdentityUnavailable, "Windows gave no address for this device, so it cannot be recognised.");
            }

            // Windows has no entry for it. The permission names its address, and the address is compared again once connected.
            if (selected.IsFoundBySearch)
            {
                return OpenAuthorizer.Evaluate(
                    policy,
                    scope,
                    buildId,
                    nowUtc,
                    selected.DeviceIdentity,
                    [new EndpointSnapshot(selected.DeviceIdentity, selected.DeviceIdentity, "found by search", DeviceRole.BluetoothLeGatt)],
                    requiredDuration);
            }

            if (entries is null)
            {
                return OpenDecision.Deny(OpenDenialReason.EndpointListUnavailable, "The list of paired devices could not be read.");
            }

            BleInventoryEntry[] same = [.. entries.Where(e =>
                string.Equals(BleEndpoint.From(e).DeviceIdentity, selected.DeviceIdentity, StringComparison.OrdinalIgnoreCase))];
            if (same.Length == 0)
            {
                return OpenDecision.Deny(OpenDenialReason.EndpointNotFound, "Windows no longer lists this adapter. Pair it, then search again.");
            }

            if (same.Any(static e => !e.IsPaired))
            {
                return OpenDecision.Deny(OpenDenialReason.NotPaired, NotPairedMessage);
            }

            // An unpaired and re-paired device gets a new stamp, so an old choice never carries over to it.
            if (same is [var current] && !string.IsNullOrWhiteSpace(current.ArrivalStamp) &&
                !(string.Equals(current.ArrivalStamp, selected.ArrivalStamp, StringComparison.Ordinal) &&
                    string.Equals(current.WindowsId, selected.WindowsId, StringComparison.OrdinalIgnoreCase)))
            {
                return OpenDecision.Deny(OpenDenialReason.ArrivalChanged, "The adapter was paired again since you chose it. Search again.");
            }

            // There is no port, so the identity also stands in for the port name. A device listed twice is refused there.
            return OpenAuthorizer.Evaluate(
                policy,
                scope,
                buildId,
                nowUtc,
                selected.DeviceIdentity,
                [.. same.Select(e => new EndpointSnapshot(
                    selected.DeviceIdentity, selected.DeviceIdentity, e.ArrivalStamp ?? string.Empty, DeviceRole.BluetoothLeGatt))],
                requiredDuration);
        }
    }
}
