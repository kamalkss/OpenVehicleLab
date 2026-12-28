namespace OpenVehicleLab.Core.Authorization;

/// <summary>
/// Pure pre-open decision logic. It never touches a serial API; callers supply an endpoint snapshot taken without
/// opening anything. Choosing a port only names a candidate; only a matching, current, build-bound grant approves it.
/// </summary>
public static class OpenAuthorizer
{
    /// <param name="requiredDuration">How long the open will stay in use. The grant must still be valid at the end of it.</param>
    public static OpenDecision Evaluate(
        OpenPolicy policy,
        OpenScope scope,
        string buildId,
        DateTimeOffset nowUtc,
        string requestedPort,
        IReadOnlyList<EndpointSnapshot> endpoints,
        TimeSpan requiredDuration)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedPort);
        ArgumentNullException.ThrowIfNull(endpoints);
        if (requiredDuration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(requiredDuration), "A run cannot last a negative time.");
        }

        if (!policy.IsLoaded)
        {
            return OpenDecision.Deny(policy.Failure, policy.FailureMessage);
        }

        OpenGrant[] scoped = [.. policy.Grants.Where(g => g.Scope == scope)];
        if (scoped.Length == 0)
        {
            return OpenDecision.Deny(OpenDenialReason.ScopeNotGranted, "No grant covers this kind of open.");
        }

        OpenGrant[] forBuild = [.. scoped.Where(g => string.Equals(g.BuildId, buildId, StringComparison.OrdinalIgnoreCase))];
        if (forBuild.Length == 0)
        {
            return OpenDecision.Deny(OpenDenialReason.BuildMismatch, "No grant is bound to this build.");
        }

        OpenGrant[] current = [.. forBuild.Where(g => g.IssuedUtc <= nowUtc && nowUtc < g.ExpiresUtc)];
        if (current.Length == 0)
        {
            return forBuild.Any(g => nowUtc >= g.ExpiresUtc)
                ? OpenDecision.Deny(OpenDenialReason.Expired, "The matching grant has expired.")
                : OpenDecision.Deny(OpenDenialReason.NotYetValid, "The matching grant is not valid yet.");
        }

        EndpointSnapshot[] named = [.. endpoints.Where(e => string.Equals(e.PortName, requestedPort, StringComparison.OrdinalIgnoreCase))];
        if (named.Length == 0)
        {
            return OpenDecision.Deny(OpenDenialReason.EndpointNotFound, "The selected port is not currently present.");
        }

        if (named.Length > 1)
        {
            return OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, "More than one endpoint claims the selected port.");
        }

        EndpointSnapshot endpoint = named[0];
        DeviceRole required = RequiredRole(scope);
        if (endpoint.ObservedRole == DeviceRole.UartLogBridge)
        {
            return OpenDecision.Deny(OpenDenialReason.LogOnlyEndpoint, "The selected endpoint is a log-only bridge, not a capture endpoint.");
        }

        if (string.IsNullOrWhiteSpace(endpoint.DeviceIdentity))
        {
            return OpenDecision.Deny(OpenDenialReason.IdentityUnavailable, "The selected endpoint exposes no device identity to match.");
        }

        if (endpoints.Count(e => string.Equals(e.DeviceIdentity, endpoint.DeviceIdentity, StringComparison.OrdinalIgnoreCase)) > 1)
        {
            return OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, "The selected device identity appears on more than one port.");
        }

        OpenGrant[] forDevice = [.. current.Where(g => string.Equals(g.DeviceIdentity, endpoint.DeviceIdentity, StringComparison.OrdinalIgnoreCase))];
        if (forDevice.Length == 0)
        {
            return OpenDecision.Deny(OpenDenialReason.IdentityMismatch, "The selected endpoint does not match any granted device identity.");
        }

        // Parsing allows at most one grant per scope, device and build, so this is normally a single grant. If more than
        // one ever reached this point, every one of them must permit capture: a conflict never resolves to "allow".
        if (!forDevice.All(g => g.Role == required))
        {
            return forDevice.Any(g => g.Role == DeviceRole.UartLogBridge)
                ? OpenDecision.Deny(OpenDenialReason.LogOnlyEndpoint, "The selected endpoint is a log-only bridge, not a capture endpoint.")
                : OpenDecision.Deny(OpenDenialReason.RoleMismatch, "The granted role does not allow capture.");
        }

        // A grant can be written for the wrong device by mistake, so the device must also be of the kind the scope needs.
        if (endpoint.ObservedRole is { } observed && observed != required)
        {
            return OpenDecision.Deny(OpenDenialReason.RoleMismatch, "The selected endpoint is not the kind of device this scope is for.");
        }

        // Without an arrival stamp a later replug could not be told apart from this arrival.
        if (string.IsNullOrWhiteSpace(endpoint.ArrivalStamp))
        {
            return OpenDecision.Deny(OpenDenialReason.ArrivalUnavailable, "The selected endpoint reports no arrival time, so a replug could not be detected.");
        }

        // The whole run, not only its start, must fall inside the grant. Never shorten the run to fit.
        if (forDevice.Any(g => nowUtc + requiredDuration > g.ExpiresUtc))
        {
            return OpenDecision.Deny(OpenDenialReason.DurationExceedsGrant, "The grant ends before the requested run would finish; request a shorter run or a new grant.");
        }

        return OpenDecision.Allow(endpoint);
    }

    /// <summary>The device role a grant for this scope must carry. A scope nobody has decided about has none.</summary>
    public static DeviceRole RequiredRole(OpenScope scope) => scope switch
    {
        OpenScope.SyntheticUsb or OpenScope.G1CanListenOnly or OpenScope.G2Reserved or OpenScope.BenchPretendCar
            or OpenScope.G3CarRead or OpenScope.G2CarListen => DeviceRole.UsbCaptureBridge,
        OpenScope.G3BluetoothAdapter or OpenScope.G3BluetoothRead => DeviceRole.BluetoothSerial,
        OpenScope.G3UsbObdAdapter or OpenScope.G3UsbObdRead or OpenScope.G4UsbObdEnhancedRead => DeviceRole.UsbObdAdapter,
        OpenScope.G3BleAdapter or OpenScope.G3BleRead or OpenScope.G4BleEnhancedRead => DeviceRole.BluetoothLeGatt,
        OpenScope.G3J2534Adapter or OpenScope.G3J2534Read or OpenScope.G4EnhancedRead => DeviceRole.J2534PassThru,
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "No device role is defined for this scope."),
    };

    /// <summary>True only when the endpoint is unchanged since it was authorized (same port, identity and arrival).</summary>
    public static bool IsSameArrival(EndpointSnapshot authorized, EndpointSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(authorized);
        ArgumentNullException.ThrowIfNull(current);
        // An empty stamp proves nothing about when the device arrived, so it is never "the same".
        return !string.IsNullOrWhiteSpace(authorized.ArrivalStamp) &&
            string.Equals(authorized.PortName, current.PortName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(authorized.DeviceIdentity, current.DeviceIdentity, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(authorized.ArrivalStamp, current.ArrivalStamp, StringComparison.Ordinal);
    }
}
