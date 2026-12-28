using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>Everything a physical acquisition command needs from its host. Tests replace each member with a fake.</summary>
internal sealed record PhysicalOpenServices(
    string PolicyPath,
    IEndpointCatalog Catalog,
    ITransportFactory TransportFactory,
    Func<DateTimeOffset> Clock,
    string BuildId,
    IEndpointLeaseRegistry? LeaseRegistry = null)
{
    public IEndpointLeaseRegistry EffectiveLeaseRegistry => LeaseRegistry ?? InProcessEndpointLeaseRegistry.Shared;
    /// <summary>Production wiring. Windows-only; callers check the platform first.</summary>
    public static PhysicalOpenServices CreateDefault()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Physical acquisition is supported only on Windows.");
        }

        return new PhysicalOpenServices(
            OpenPolicyLocation.DefaultPath(),
            new WindowsEndpointCatalog(),
            new SerialTransportFactory(),
            static () => DateTimeOffset.UtcNow,
            CurrentBuildId());
    }

    private static readonly Lazy<string> CachedBuildId = new(
        static () => BuildIdentity.Compute(BuildIdentity.CollectInputs(typeof(PhysicalOpenServices).Assembly)));

    /// <summary>
    /// Identity of this build, derived from every OpenVehicleLab assembly the CLI uses (see <see cref="BuildIdentity"/>).
    /// A grant is only valid for the exact build that was reviewed; a changed build needs a new grant.
    /// </summary>
    public static string CurrentBuildId() => CachedBuildId.Value;
}
