using OpenVehicleLab.Adapters.Wire;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>An unopened physical transport. The creator owns it and must dispose it exactly once (see IdempotentTransportCloser).</summary>
internal interface IOpenableTransport : IClosedPolicyTransport
{
}
