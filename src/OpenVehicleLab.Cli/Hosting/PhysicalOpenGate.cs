using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>
/// Shared pre-open gate for every physical acquisition command. Construct no serial adapter before
/// <see cref="Authorize"/> returns an allowed decision, and call <see cref="Revalidate"/> immediately before creating one.
/// Replay and simulation never call this class and never receive a transport factory.
/// </summary>
internal static class PhysicalOpenGate
{
    /// <summary>Loads the local policy first, so a missing policy denies before any enumeration happens.</summary>
    public static OpenDecision Authorize(PhysicalOpenServices services, OpenScope scope, string portName, TimeSpan requiredDuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        OpenPolicy policy = OpenPolicy.Load(services.PolicyPath);
        if (!policy.IsLoaded)
        {
            return OpenDecision.Deny(policy.Failure, policy.FailureMessage);
        }

        IReadOnlyList<EndpointSnapshot> endpoints;
        try
        {
            endpoints = services.Catalog.Snapshot();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // An endpoint list that cannot be read proves nothing about the device, so it denies.
            return OpenDecision.Deny(OpenDenialReason.EndpointListUnavailable, "The list of present devices could not be read.");
        }

        return OpenAuthorizer.Evaluate(policy, scope, services.BuildId, services.Clock(), portName, endpoints, requiredDuration);
    }

    /// <summary>
    /// Re-reads the policy and endpoint list. Denies if the grant lapsed or the device re-arrived, changed identity or
    /// became ambiguous since <paramref name="authorized"/> was approved. Selection is never cached across runs.
    /// </summary>
    public static OpenDecision Revalidate(PhysicalOpenServices services, OpenScope scope, EndpointSnapshot authorized, TimeSpan requiredDuration)
    {
        ArgumentNullException.ThrowIfNull(authorized);
        OpenDecision fresh = Authorize(services, scope, authorized.PortName, requiredDuration);
        if (!fresh.IsAllowed)
        {
            return fresh;
        }

        return OpenAuthorizer.IsSameArrival(authorized, fresh.Endpoint!)
            ? fresh
            : OpenDecision.Deny(OpenDenialReason.ArrivalChanged, "The device changed since it was selected; select the port again.");
    }

    /// <summary>
    /// Opens <paramref name="transport"/> with the last possible check before and the first possible check after. Both
    /// re-read the policy, the clock and the present-device list. A failed check before opening leaves the port closed;
    /// a failed check after opening is reported with <paramref name="portOpened"/> true, and the caller must close the
    /// transport without reading or writing anything. The transport remains owned by the caller.
    /// </summary>
    public static OpenDecision OpenRevalidated(
        PhysicalOpenServices services,
        OpenScope scope,
        EndpointSnapshot authorized,
        TimeSpan requiredDuration,
        IOpenableTransport transport,
        out bool portOpened,
        IEndpointLease? heldLease = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        portOpened = false;
        OpenDecision before = Revalidate(services, scope, authorized, requiredDuration);
        if (!before.IsAllowed)
        {
            return before;
        }

        IEndpointLeaseRegistry leaseRegistry = services.EffectiveLeaseRegistry;
        if (leaseRegistry.IsQuarantined(authorized.PortName) ||
            (!string.IsNullOrWhiteSpace(authorized.DeviceIdentity) && leaseRegistry.IsQuarantined(authorized.DeviceIdentity)))
        {
            return OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, "The endpoint is quarantined due to a previous faulted close and cannot be reused until resolved.");
        }

        if (heldLease is null)
        {
            if (leaseRegistry.IsLeased(authorized.PortName) ||
                (!string.IsNullOrWhiteSpace(authorized.DeviceIdentity) && leaseRegistry.IsLeased(authorized.DeviceIdentity)))
            {
                return OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, "The endpoint is already leased by another active acquisition session.");
            }
        }
        else if (heldLease.IsReleased || heldLease.IsQuarantined)
        {
            return OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, "The held endpoint lease is no longer valid.");
        }

        transport.Open();
        portOpened = true;
        return Revalidate(services, scope, authorized, requiredDuration);
    }

    /// <summary>Acquires a session-scoped CLI lease on the shared <see cref="IEndpointLeaseRegistry"/>.</summary>
    public static bool TryAcquireLease(
        PhysicalOpenServices services,
        EndpointSnapshot authorized,
        out IEndpointLease? lease,
        out string? conflictReason)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(authorized);
        var descriptor = new ClosedPolicyEndpointDescriptor(
            DeviceRole.UsbCaptureBridge,
            authorized.DeviceIdentity,
            Interface: "Ports",
            CurrentPort: authorized.PortName,
            Generation: 1,
            ArrivalStamp: authorized.ArrivalStamp);
        return services.EffectiveLeaseRegistry.TryAcquire(descriptor, "cli", out lease, out conflictReason);
    }

    /// <summary>Writes the denial line shared by both commands; it says truthfully whether the port had been opened.</summary>
    public static void WriteDenial(TextWriter error, OpenDecision decision, bool portWasOpened = false)
    {
        ArgumentNullException.ThrowIfNull(decision);
        string outcome = portWasOpened
            ? "The port was opened and closed again; nothing was read or written."
            : "No port was opened.";
        error.WriteLine($"Physical open denied ({decision.Reason}): {decision.Message} {outcome}");
        error.WriteLine($"Policy file: {OpenPolicyLocation.FileName} in the local OpenVehicleLab application-data folder (outside Git). This build id: {PhysicalOpenServices.CurrentBuildId()}.");
    }
}
