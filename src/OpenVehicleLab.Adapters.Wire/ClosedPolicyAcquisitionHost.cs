using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire;

public enum ClosedPolicyCompositionMode
{
    /// <summary>Ordinary builds: physical endpoint opens are locked closed-by-default.</summary>
    LockedClosed = 0,

    /// <summary>Explicitly approved bench composition only; still requires a valid policy grant and lease.</summary>
    ApprovedBench = 1,

    /// <summary>The car build, and the command line's desk-bench listening. Can open only the car scopes, and still needs a grant and a lease.</summary>
    ApprovedCarReader = 2,
}

public sealed record ClosedPolicyHostConfig(
    ClosedPolicyCompositionMode CompositionMode,
    string PolicyPath,
    IPnpPortInventoryProvider Inventory,
    IClosedPolicyTransportFactory? TransportFactory,
    IEndpointLeaseRegistry LeaseRegistry,
    Func<DateTimeOffset> Clock,
    string BuildId,
    string OwnerId)
{
    public static ClosedPolicyHostConfig CreateLockedDefault(
        string? policyPath = null,
        IPnpPortInventoryProvider? inventory = null,
        IEndpointLeaseRegistry? leaseRegistry = null,
        Func<DateTimeOffset>? clock = null,
        string? buildId = null,
        string ownerId = "desktop") =>
        new(
            ClosedPolicyCompositionMode.LockedClosed,
            policyPath ?? OpenPolicyLocation.DefaultPath(),
            inventory ?? EmptyInventoryProvider.Instance,
            TransportFactory: null,
            leaseRegistry ?? InProcessEndpointLeaseRegistry.Shared,
            clock ?? (static () => DateTimeOffset.UtcNow),
            string.IsNullOrWhiteSpace(buildId) ? "locked-default" : buildId,
            ownerId);

    public static ClosedPolicyHostConfig CreateBenchComposition(
        bool allowBenchComposition,
        string policyPath,
        IPnpPortInventoryProvider inventory,
        IClosedPolicyTransportFactory transportFactory,
        IEndpointLeaseRegistry? leaseRegistry = null,
        Func<DateTimeOffset>? clock = null,
        string? buildId = null,
        string ownerId = "desktop")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyPath);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(transportFactory);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        if (!allowBenchComposition)
        {
            return CreateLockedDefault(
                policyPath,
                inventory,
                leaseRegistry,
                clock,
                buildId,
                ownerId);
        }

        return new ClosedPolicyHostConfig(
            ClosedPolicyCompositionMode.ApprovedBench,
            policyPath,
            inventory,
            transportFactory,
            leaseRegistry ?? InProcessEndpointLeaseRegistry.Shared,
            clock ?? (static () => DateTimeOffset.UtcNow),
            string.IsNullOrWhiteSpace(buildId) ? "bench-uninitialized" : buildId,
            ownerId);
    }

    public static ClosedPolicyHostConfig CreateCarReaderComposition(
        string policyPath,
        IPnpPortInventoryProvider inventory,
        IClosedPolicyTransportFactory transportFactory,
        string buildId,
        IEndpointLeaseRegistry? leaseRegistry = null,
        Func<DateTimeOffset>? clock = null,
        string ownerId = "desktop-car")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyPath);
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(transportFactory);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        return new ClosedPolicyHostConfig(
            ClosedPolicyCompositionMode.ApprovedCarReader,
            policyPath,
            inventory,
            transportFactory,
            leaseRegistry ?? InProcessEndpointLeaseRegistry.Shared,
            clock ?? (static () => DateTimeOffset.UtcNow),
            buildId,
            ownerId);
    }

    private sealed class EmptyInventoryProvider : IPnpPortInventoryProvider
    {
        public static readonly EmptyInventoryProvider Instance = new();
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => [];
    }
}

public sealed record ClosedPolicyOpenResult(
    bool IsAllowed,
    OpenDecision Decision,
    ClosedPolicyEndpointDescriptor? Descriptor,
    IEndpointLease? Lease,
    IClosedPolicyTransport? Transport,
    bool PortOpened,
    string? LeaseConflictReason = null);

/// <summary>
/// Shared closed-policy open gate for Desktop and CLI: enforces default lockout, G2 profile separation,
/// pre-open PnP re-resolution, mutual-exclusion lease acquisition, and immediate post-open arrival re-check.
/// </summary>
public static class ClosedPolicyAcquisitionHost
{
    public static ClosedPolicyOpenResult TryOpenRevalidated(
        ClosedPolicyHostConfig config,
        OpenScope scope,
        ClosedPolicyEndpointDescriptor selectedEndpoint,
        TimeSpan requiredDuration,
        int readBufferSize = 65_536,
        int writeBufferSize = 512,
        long nextGeneration = 1,
        int baudRate = UsbObdAdapters.DefaultBaudRate)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(selectedEndpoint);

        if (scope is OpenScope.G3BleAdapter or OpenScope.G3BleRead or OpenScope.G4BleEnhancedRead)
        {
            return Denied(OpenDenialReason.RoleMismatch, "A Bluetooth LE adapter has no port. It is never opened here.");
        }

        if (scope is OpenScope.G3J2534Adapter or OpenScope.G3J2534Read or OpenScope.G4EnhancedRead)
        {
            return Denied(OpenDenialReason.RoleMismatch, "A J2534 interface has no port. It is never opened here.");
        }

        bool isUsbObd = scope is OpenScope.G3UsbObdAdapter or OpenScope.G3UsbObdRead or OpenScope.G4UsbObdEnhancedRead;
        if (baudRate != UsbObdAdapters.DefaultBaudRate && !(isUsbObd && UsbObdAdapters.BaudRates.Contains(baudRate)))
        {
            throw new ArgumentOutOfRangeException(nameof(baudRate), baudRate, "This speed is not reviewed for this kind of device.");
        }

        bool isCarScope = scope is OpenScope.BenchPretendCar or OpenScope.G3CarRead or OpenScope.G2CarListen
            or OpenScope.G3BluetoothAdapter or OpenScope.G3BluetoothRead || isUsbObd;
        ClosedPolicyCompositionMode needed = isCarScope
            ? ClosedPolicyCompositionMode.ApprovedCarReader
            : ClosedPolicyCompositionMode.ApprovedBench;
        if (config.CompositionMode != needed || config.TransportFactory is null)
        {
            return Denied(
                OpenDenialReason.ScopeNotGranted,
                "Physical acquisition is locked closed-by-default in ordinary builds.");
        }

        if (scope == OpenScope.G2Reserved)
        {
            return Denied(
                OpenDenialReason.ScopeNotGranted,
                "G2 vehicle composition requires a distinct G2 profile and explicit owner approval.");
        }

        OpenPolicy policy = OpenPolicy.Load(config.PolicyPath);
        ClosedPolicyResolutionResult preCheck = ClosedPolicyEndpointSelector.RevalidateAndAuthorize(
            policy,
            scope,
            config.BuildId,
            config.Clock(),
            selectedEndpoint,
            config.Inventory,
            requiredDuration,
            nextGeneration);

        if (!preCheck.IsAllowed || preCheck.Descriptor is null)
        {
            return new ClosedPolicyOpenResult(
                IsAllowed: false,
                preCheck.Decision,
                preCheck.Descriptor,
                Lease: null,
                Transport: null,
                PortOpened: false);
        }

        if (!config.LeaseRegistry.TryAcquire(preCheck.Descriptor, config.OwnerId, out IEndpointLease? lease, out string? conflictReason) || lease is null)
        {
            return new ClosedPolicyOpenResult(
                IsAllowed: false,
                OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, conflictReason ?? "The endpoint lease could not be acquired."),
                preCheck.Descriptor,
                Lease: null,
                Transport: null,
                PortOpened: false,
                LeaseConflictReason: conflictReason);
        }

        IClosedPolicyTransport? transport = null;
        try
        {
            transport = config.TransportFactory.Create(preCheck.Descriptor, readBufferSize, writeBufferSize, baudRate);
            transport.Open();

            OpenPolicy postPolicy = OpenPolicy.Load(config.PolicyPath);
            ClosedPolicyResolutionResult postCheck = ClosedPolicyEndpointSelector.RevalidateAndAuthorize(
                postPolicy,
                scope,
                config.BuildId,
                config.Clock(),
                preCheck.Descriptor,
                config.Inventory,
                requiredDuration,
                nextGeneration + 1);

            if (!postCheck.IsAllowed)
            {
                transport.Dispose();
                lease.Dispose();
                return new ClosedPolicyOpenResult(
                    IsAllowed: false,
                    postCheck.Decision,
                    postCheck.Descriptor,
                    Lease: null,
                    Transport: null,
                    PortOpened: true);
            }

            return new ClosedPolicyOpenResult(
                IsAllowed: true,
                postCheck.Decision,
                postCheck.Descriptor,
                lease,
                transport,
                PortOpened: true);
        }
        catch
        {
            transport?.Dispose();
            lease.Dispose();
            throw;
        }
    }

    private static ClosedPolicyOpenResult Denied(OpenDenialReason reason, string message) =>
        new(false, OpenDecision.Deny(reason, message), null, null, null, PortOpened: false);
}
