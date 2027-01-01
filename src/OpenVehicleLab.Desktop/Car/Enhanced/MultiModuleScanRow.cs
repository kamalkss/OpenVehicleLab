using OpenVehicleLab.Core.Diagnostics.Enhanced;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>One module of the list, whether it is to be asked, and what came of it.</summary>
/// <param name="Codes">The number of fault codes, when it answered.</param>
/// <param name="Kwp">True when the codes were read with the older KWP 18 request.</param>
internal sealed record MultiModuleScanRow(
    CatalogModule Module, bool Included = true, MultiModuleScanStatus Status = MultiModuleScanStatus.Waiting, int Codes = 0,
    bool Kwp = false)
{
    public string Text
    {
        get
        {
            string extended = Module.Target.ExtendedAddress is { } address ? $" (extra address {address:X2})" : string.Empty;
            string state = !Included ? "Left out" : Status switch
            {
                MultiModuleScanStatus.Waiting => "Waiting",
                MultiModuleScanStatus.Scanning => "Scanning",
                MultiModuleScanStatus.Answered => $"Answered ({Codes} {(Codes == 1 ? "code" : "codes")}, {(Kwp ? "KWP 0x18" : "UDS 0x19")})",
                MultiModuleScanStatus.NoAnswer => "No answer",
                MultiModuleScanStatus.SecurityGateway => "Security gateway (NRC 0x33)",
                MultiModuleScanStatus.NotSupported => "Not supported (NRC 0x11)",
                MultiModuleScanStatus.NeitherSupported => "Neither UDS 0x19 nor KWP 0x18 supported",
                _ => "Refused",
            };
            return $"{Module.Name}   {Module.Target.TxCanId} → {Module.Target.RxCanId}{extended}   {state}";
        }
    }
}
