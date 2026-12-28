namespace OpenVehicleLab.Cli.Hosting;

/// <summary>
/// The only place a physical serial adapter is constructed. It is called solely after a pre-open authorization allowed
/// the endpoint, so a call counter on a fake proves denied requests construct nothing.
/// </summary>
internal interface ITransportFactory
{
    IOpenableTransport Create(string portName, int readBufferSize, int writeBufferSize);
}
