using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Immutable local descriptor of a candidate USB/serial endpoint as observed from read-only PnP inventory.
/// Preserves privacy by keeping device identifiers local and never probing unknown endpoints.
/// </summary>
public sealed record ClosedPolicyEndpointDescriptor(
    DeviceRole Role,
    string? DeviceInstanceId,
    string? Interface,
    string CurrentPort,
    long Generation,
    string? ArrivalStamp = null,
    string? HardwareDescription = null);

/// <summary>
/// One currently-present Ports-class device reported by read-only Plug and Play inventory.
/// </summary>
public sealed record PnpPortInventoryEntry(
    string PortName,
    string InstanceId,
    long? LastArrivalFileTime,
    string? ParentInstanceId = null,
    long? ParentLastArrivalFileTime = null,
    string? Interface = null,
    string? HardwareDescription = null);

/// <summary>
/// Read-only PnP inventory boundary. Implementations must never open or probe serial ports.
/// </summary>
public interface IPnpPortInventoryProvider
{
    IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts();
}

/// <summary>
/// Unopened physical or synthetic transport behind the reviewed factory boundary.
/// </summary>
public interface IClosedPolicyTransport : IDisposable
{
    Stream BaseStream { get; }

    int BytesToRead { get; }

    void Open();
}

/// <summary>
/// The sole boundary permitted to construct a physical transport after closed-policy authorization and lease acquisition.
/// </summary>
public interface IClosedPolicyTransportFactory
{
    IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize);

    /// <summary>The same at another speed. Only a factory that supports USB OBD-II adapters needs this.</summary>
    IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize, int baudRate) =>
        baudRate == UsbObdAdapters.DefaultBaudRate
            ? Create(endpoint, readBufferSize, writeBufferSize)
            : throw new NotSupportedException("This port factory supports one speed only.");
}
