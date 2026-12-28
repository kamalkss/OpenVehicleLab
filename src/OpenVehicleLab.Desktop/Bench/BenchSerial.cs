using System.IO;
using System.IO.Ports;
using System.Runtime.Versioning;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Cli.Hosting;

namespace OpenVehicleLab.Desktop.Bench;

/// <summary>Read-only Plug and Play listing of the ports present right now. Nothing is opened.</summary>
[SupportedOSPlatform("windows")]
internal sealed class BenchPortInventory : IPnpPortInventoryProvider
{
    public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() =>
        [.. SetupApiPortReader.ReadPresentPorts().Select(d => new PnpPortInventoryEntry(
            d.PortName,
            d.InstanceId,
            d.LastArrivalFileTime,
            d.ParentInstanceId,
            d.ParentLastArrivalFileTime))];
}

/// <summary>Constructs the serial port only after the closed-policy host allowed the endpoint.</summary>
internal sealed class BenchSerialTransportFactory : IClosedPolicyTransportFactory
{
    public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize) =>
        Create(endpoint, readBufferSize, writeBufferSize, UsbObdAdapters.DefaultBaudRate);

    public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize, int baudRate) =>
        new Transport(new SerialPort(endpoint.CurrentPort, baudRate, Parity.None, 8, StopBits.One)
        {
            DtrEnable = false,
            RtsEnable = false,
            ReadBufferSize = readBufferSize,
            WriteBufferSize = writeBufferSize,
            WriteTimeout = 2000,
        });

    private sealed class Transport(SerialPort port) : IClosedPolicyTransport
    {
        public Stream BaseStream => port.BaseStream;

        public int BytesToRead => port.BytesToRead;

        public void Open() => port.Open();

        public void Dispose() => port.Dispose();
    }
}
