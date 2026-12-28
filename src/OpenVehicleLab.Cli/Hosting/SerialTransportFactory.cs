using System.IO.Ports;
using OpenVehicleLab.Adapters.Wire;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>Production factory: 115200 8N1, DTR and RTS low, matching the previous inline construction.</summary>
internal sealed class SerialTransportFactory : ITransportFactory, IClosedPolicyTransportFactory
{
    public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return Create(endpoint.CurrentPort, readBufferSize, writeBufferSize);
    }

    public IOpenableTransport Create(string portName, int readBufferSize, int writeBufferSize) =>
        new SerialTransport(new SerialPort(portName, 115200, Parity.None, 8, StopBits.One)
        {
            DtrEnable = false,
            RtsEnable = false,
            DiscardNull = false,
            ReadBufferSize = readBufferSize,
            WriteBufferSize = writeBufferSize,
            WriteTimeout = 2000,
        });

    private sealed class SerialTransport(SerialPort port) : IOpenableTransport
    {
        public Stream BaseStream => port.BaseStream;

        public int BytesToRead => port.BytesToRead;

        public void Open() => port.Open();

        public void Dispose() => port.Dispose();
    }
}
