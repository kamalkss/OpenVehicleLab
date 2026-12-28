using System.Globalization;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire;

public sealed record J2534HostConfig(
    ClosedPolicyCompositionMode CompositionMode,
    string PolicyPath,
    IJ2534LibraryLoader Loader,
    IEndpointLeaseRegistry LeaseRegistry,
    Func<DateTimeOffset> Clock,
    string BuildId,
    string OwnerId);

/// <summary>An open interface. Nothing has connected to the car's network. Disposing closes and unloads everything.</summary>
public sealed class J2534Connection : IDisposable
{
    private readonly IEndpointLease _lease;
    private readonly FileStream _dll;
    private int _disposed;

    internal J2534Connection(IJ2534Library library, uint deviceId, IEndpointLease lease, FileStream dll)
    {
        Library = library;
        DeviceId = deviceId;
        _lease = lease;
        _dll = dll;
    }

    public IJ2534Library Library { get; }

    public uint DeviceId { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Library.Close(DeviceId);
        }
        catch (IOException)
        {
            // An unplugged interface cannot be closed. It is unloaded below either way.
        }
        finally
        {
            Library.Dispose();
            _dll.Dispose();
            _lease.Dispose();
        }
    }
}

public sealed record J2534OpenResult(OpenDecision Decision, J2534Connection? Connection = null) : IDisposable
{
    public bool IsAllowed => Decision.IsAllowed;

    public void Dispose() => Connection?.Dispose();
}

/// <summary>
/// The open gate for J2534 interfaces. It follows <see cref="BleAcquisitionHost"/>: the permission and the driver file
/// are checked before the driver is loaded, again before the interface is opened, and again once it is open. The file
/// is held open from before its contents are compared until the interface is closed, so what runs is what was allowed.
/// </summary>
public static class J2534AcquisitionHost
{
    /// <exception cref="IOException">The open was allowed, but the driver or the interface failed.</exception>
    public static J2534OpenResult TryOpen(J2534HostConfig config, OpenScope scope, J2534Endpoint selected, TimeSpan requiredDuration)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(selected);
        if (scope is not (OpenScope.G3J2534Adapter or OpenScope.G3J2534Read or OpenScope.G4EnhancedRead))
        {
            return Denied(OpenDenialReason.RoleMismatch, "This permission is not for a J2534 interface.");
        }

        if (config.CompositionMode != ClosedPolicyCompositionMode.ApprovedCarReader)
        {
            return Denied(OpenDenialReason.ScopeNotGranted, "Physical acquisition is locked closed-by-default in ordinary builds.");
        }

        FileStream? dll = J2534Adapters.OpenDll(selected.FunctionLibraryPath, out J2534Bitness bitness, out string? hash);
        IEndpointLease? lease = null;
        IJ2534Library? library = null;
        J2534OpenResult? result = null;
        try
        {
            if (J2534DriverEntry.ProblemWith(selected.Version, bitness, hash) is { } problem)
            {
                return Denied(
                    bitness == J2534Bitness.Missing ? OpenDenialReason.EndpointNotFound : OpenDenialReason.ProfileNotReviewed,
                    problem);
            }

            if (!string.Equals(hash, selected.DllSha256Hex, StringComparison.OrdinalIgnoreCase))
            {
                return Denied(OpenDenialReason.IdentityMismatch, "The driver's file changed since you chose it. Search again.");
            }

            string identity = J2534Endpoint.IdentityOf(selected.Version, hash!);
            OpenDecision decision = Authorize();
            if (!decision.IsAllowed)
            {
                return new J2534OpenResult(decision);
            }

            var key = new ClosedPolicyEndpointDescriptor(DeviceRole.J2534PassThru, identity, null, identity, 1);
            if (!config.LeaseRegistry.TryAcquire(key, config.OwnerId, out lease, out _) || lease is null)
            {
                return Denied(OpenDenialReason.EndpointAmbiguous, "This interface is already in use by the app.");
            }

            try
            {
                library = config.Loader.Load(selected.FunctionLibraryPath);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The loader's own message names the file's path, so it is not passed on.
                throw new IOException("The J2534 driver could not be loaded. Install or repair the adapter's driver.");
            }

            decision = Authorize();
            if (!decision.IsAllowed)
            {
                return new J2534OpenResult(decision);
            }

            uint device;
            try
            {
                device = library.Open();
            }
            catch (J2534Exception ex)
            {
                throw new IOException(
                    $"The J2534 interface did not open (error {ex.Code}). Check that the adapter is plugged into this PC and that no other program is using it.");
            }

            var connection = new J2534Connection(library, device, lease, dll!);
            library = null;
            lease = null;
            dll = null;
            try
            {
                decision = Authorize();
                result = decision.IsAllowed ? new J2534OpenResult(decision, connection) : new J2534OpenResult(decision);
                return result;
            }
            finally
            {
                if (result?.Connection is null)
                {
                    connection.Dispose();
                }
            }

            OpenDecision Authorize() => OpenAuthorizer.Evaluate(
                OpenPolicy.Load(config.PolicyPath),
                scope,
                config.BuildId,
                config.Clock(),
                identity,
                [new EndpointSnapshot(identity, identity, hash!, DeviceRole.J2534PassThru)],
                requiredDuration);
        }
        finally
        {
            try
            {
                library?.Dispose();
            }
            finally
            {
                dll?.Dispose();
                lease?.Dispose();
            }
        }
    }

    private static J2534OpenResult Denied(OpenDenialReason reason, string message) => new(OpenDecision.Deny(reason, message));
}

public static partial class J2534Adapters
{
    /// <summary>Asks the interface about itself and closes it. It never connects to the car's network.</summary>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    /// <exception cref="IOException">The interface could not be reached.</exception>
    public static Task<AdapterCheck> CheckAsync(
        J2534HostConfig config, J2534Endpoint endpoint, TimeSpan duration, CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using J2534OpenResult result = J2534AcquisitionHost.TryOpen(config, OpenScope.G3J2534Adapter, endpoint, duration);
            if (result.Connection is not { } connection)
            {
                throw new OpenRefusedException(result.Decision.Reason, $"Not opened ({OpenScope.G3J2534Adapter}): {result.Decision.Message}");
            }

            J2534Version version = connection.Library.ReadVersion(connection.DeviceId);
            int? millivolts = connection.Library.ReadBatteryVoltageMillivolts(connection.DeviceId);
            double? volts = millivolts is > 0 and < 100_000 ? millivolts / 1000.0 : null;
            string identity = $"firmware {Clean(version.Firmware)}, driver {Clean(version.Dll)}, interface {Clean(version.Api)}";
            string summary = string.Join(
                Environment.NewLine,
                new[]
                {
                    $"The interface answered: {endpoint}.",
                    $"Versions: {identity}.",
                    "Battery voltage: " + (volts is { } v
                        ? v.ToString("0.0", CultureInfo.InvariantCulture) + " V (compare with a meter)"
                        : "not available"),
                    J2534CloneGuard.Caution(endpoint.Vendor, endpoint.Name),
                }.Where(static line => line is not null));
            return new AdapterCheck($"J2534 {endpoint.Vendor} {endpoint.Name}", identity, volts, AdaptiveTiming: false)
            {
                CustomSummary = summary,
            };
        },
        cancellationToken);
}
